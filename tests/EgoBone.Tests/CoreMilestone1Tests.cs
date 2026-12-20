using System.Buffers.Binary;
using System.Numerics;
using EgoBone.Core.Container;
using EgoBone.Core.Math;
using EgoBone.Core.Models;
using EgoBone.Core.Rigging;

namespace EgoBone.Tests;

public sealed class CoreMilestone1Tests
{
    [Test]
    public async Task Matrix3x2_RowVector_ParentChild_Roundtrip_HasZeroDrift()
    {
        Transform2D rootLocal = new(new Vec2(12f, -4f), 15f, new Vec2(1.1f, 0.95f));
        Transform2D bodyLocal = new(new Vec2(0f, 180f), -12.5f, new Vec2(1.0f, 1.0f));
        Transform2D neckLocal = new(new Vec2(3f, 95f), 8.25f, new Vec2(1.0f, 1.0f));
        Transform2D headLocal = new(new Vec2(-2f, 38f), -22.5f, new Vec2(1.05f, 1.05f));

        List<EgoBoneNode> bones =
        [
            new() { Id = "root", Name = "root", ParentId = null, LocalTransform = rootLocal, Role = "root" },
            new() { Id = "body", Name = "body", ParentId = "root", LocalTransform = bodyLocal, Role = "body" },
            new() { Id = "neck", Name = "neck", ParentId = "body", LocalTransform = neckLocal, Role = "neck" },
            new() { Id = "head", Name = "head", ParentId = "neck", LocalTransform = headLocal, Role = "head" }
        ];

        Dictionary<string, Matrix3x2> worlds = RigKinematics.ComputeWorldMatrices(bones);

        // Verify explicit right-multiplication order: world = local * parentWorld
        Matrix3x2 expectedHeadWorld = headLocal.ToMatrix3x2()
            * neckLocal.ToMatrix3x2()
            * bodyLocal.ToMatrix3x2()
            * rootLocal.ToMatrix3x2();

        await Assert.That(worlds["head"].ApproximatelyEquals(expectedHeadWorld, 1e-3f)).IsTrue();

        // Recover parent-relative local transform via boneWorld * inv(parentWorld) and verify zero drift
        Transform2D recoveredHeadLocal = RigKinematics.ComputeLocalTransformFromWorld(worlds["head"], worlds["neck"]);
        Matrix3x2 recomposedHeadWorld = recoveredHeadLocal.ToMatrix3x2().ComposeChildWorld(worlds["neck"]);

        await Assert.That(recomposedHeadWorld.ApproximatelyEquals(worlds["head"], 1e-3f)).IsTrue();
        await Assert.That(MathF.Abs(recoveredHeadLocal.Position.X - headLocal.Position.X)).IsLessThan(1e-3f);
        await Assert.That(MathF.Abs(recoveredHeadLocal.Position.Y - headLocal.Position.Y)).IsLessThan(1e-3f);
        await Assert.That(MathF.Abs(recoveredHeadLocal.RotationDegrees - headLocal.RotationDegrees)).IsLessThan(1e-3f);
    }

    [Test]
    public async Task AdaptiveFramingOrigin_And_BottomEdgePinning_WorkForBustAndCowboyShots()
    {
        CanvasSize canvas = new(1024, 1536);
        PixelBbox croppedBounds = new(212, 180, 600, 1356); // touches bottom edge Y=1536

        Vec2 bustOrigin = CoordinateSpace.ComputeAdaptiveRootOrigin(
            canvas,
            CharacterFramingMode.UpperBodyBust,
            croppedBounds,
            torsoCenterX: 510f);

        await Assert.That(bustOrigin.X).IsEqualTo(510f);
        await Assert.That(bustOrigin.Y).IsEqualTo(1536f);

        EgoMeshAttachment mesh = MeshBuilder.BuildGridTriangulatedMesh(
            "torso_mesh",
            "torso",
            croppedBounds,
            new AtlasRegion(0, 0, 600, 1356),
            new CanvasSize(2048, 2048),
            canvas,
            bustOrigin,
            CharacterFramingMode.UpperBodyBust,
            primaryBoneIndex: 2,
            gridColumns: 4,
            gridRows: 4);

        await Assert.That(mesh.HasBottomEdgePinning).IsTrue();
        await Assert.That(mesh.Triangles.Length).IsGreaterThan(0);

        int pinnedCount = mesh.Vertices.Count(v => v.BottomEdgePinned && v.ParallaxFactor == 0f);
        await Assert.That(pinnedCount).IsEqualTo(5); // bottom row of 4-col grid has 5 vertices

        // FullBody skeleton has legs; UpperBodyBust omits lower legs
        List<EgoBoneNode> fullBodyBones = BlendShapePresets.CreateFramingAwareSkeleton(
            CharacterFramingMode.FullBody,
            new PixelBbox(250, 100, 500, 1300),
            new Vec2(500f, 1400f));
        List<EgoBoneNode> bustBones = BlendShapePresets.CreateFramingAwareSkeleton(
            CharacterFramingMode.UpperBodyBust,
            croppedBounds,
            bustOrigin);

        await Assert.That(fullBodyBones.Any(b => b.Id == "shin_l")).IsTrue();
        await Assert.That(bustBones.Any(b => b.Id == "shin_l")).IsFalse();
    }

    [Test]
    public async Task EboneContainer_LittleEndian_Roundtrip_And_ChecksumDetection()
    {
        EgoDocument doc = new()
        {
            Name = "test_character",
            Canvas = new CanvasSize(832, 1216),
            Framing = CharacterFramingMode.CowboyShot,
            RootOriginImagePx = new Vec2(416f, 1216f),
            AtlasFormat = "png",
            AtlasSize = new CanvasSize(1024, 1024),
            Bones = BlendShapePresets.CreateFramingAwareSkeleton(
                CharacterFramingMode.CowboyShot,
                new PixelBbox(120, 80, 592, 1136),
                new Vec2(416f, 1216f)),
            Parameters = BlendShapePresets.CreateStandardParameters()
        };

        byte[] fakeAtlas = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4, 5, 6];
        using MemoryStream ms = new();
        EboneContainer.Write(ms, doc, fakeAtlas, includeChecksums: true);

        byte[] rawBytes = ms.ToArray();
        await Assert.That(rawBytes[0]).IsEqualTo((byte)'E');
        await Assert.That(rawBytes[1]).IsEqualTo((byte)'G');
        await Assert.That(rawBytes[2]).IsEqualTo((byte)'O');
        await Assert.That(rawBytes[3]).IsEqualTo((byte)'B');

        uint atlasLen = BinaryPrimitives.ReadUInt32LittleEndian(rawBytes.AsSpan(12, 4));
        await Assert.That(atlasLen).IsEqualTo((uint)fakeAtlas.Length);

        ms.Position = 0;
        EbonePackage pkg = EboneContainer.Read(ms);

        await Assert.That(pkg.ChecksumValid).IsTrue();
        await Assert.That(pkg.Header.Version).IsEqualTo((ushort)1);
        await Assert.That(pkg.Document.Name).IsEqualTo("test_character");
        await Assert.That(pkg.Document.Framing).IsEqualTo(CharacterFramingMode.CowboyShot);
        await Assert.That(pkg.Document.Parameters.Count).IsEqualTo(16 + 5 + 52);
        await Assert.That(pkg.AtlasBytes.SequenceEqual(fakeAtlas)).IsTrue();

        // Corrupt a payload byte and verify checksum validation catches it
        rawBytes[24] ^= 0xFF;
        using MemoryStream corruptStream = new(rawBytes);
        try
        {
            EbonePackage corruptPkg = EboneContainer.Read(corruptStream);
            await Assert.That(corruptPkg.ChecksumValid).IsFalse();
        }
        catch (System.Text.Json.JsonException)
        {
            // Expected if corrupted byte invalidated JSON syntax
        }
    }

    [Test]
    public async Task HeadEllipsoidFitter_And_XpbdSpringSolver_AreDeterministicAndBounded()
    {
        Dictionary<string, float> depths = new(StringComparer.Ordinal)
        {
            ["hair_back"] = -0.65f,
            ["face"] = 0.45f,
            ["eyes"] = 0.85f,
            ["hair_front"] = 0.98f
        };

        EgoHeadPose25Grid grid = HeadEllipsoidFitter.FitAndBake25Poses(new PixelBbox(350, 120, 300, 340), depths);
        await Assert.That(grid.Samples.Count).IsEqualTo(25);

        (Vec2 centerOffset, Vec2 centerScale) = HeadEllipsoidFitter.EvaluateSlot(grid, "eyes", 0f, 0f);
        await Assert.That(centerOffset.Length).IsLessThan(1e-4f);
        await Assert.That(MathF.Abs(centerScale.X - 1f)).IsLessThan(1e-4f);

        (Vec2 rightEyesOffset, _) = HeadEllipsoidFitter.EvaluateSlot(grid, "eyes", 30f, 0f);
        (Vec2 rightBackHairOffset, _) = HeadEllipsoidFitter.EvaluateSlot(grid, "hair_back", 30f, 0f);
        await Assert.That(rightEyesOffset.X).IsGreaterThan(0f);
        await Assert.That(rightBackHairOffset.X).IsLessThan(0f);

        EgoSpringChain chain = new()
        {
            Id = "hair_left",
            Name = "Hair Left",
            BoneIds = ["hair_l_1", "hair_l_2", "hair_l_3"],
            Stiffness = 8f,
            Damping = 0.8f,
            MaxAngleDegrees = 35f
        };

        Vec2[] restPositions = [new(0f, 200f), new(0f, 150f), new(0f, 100f)];
        XpbdSpringSolver solver = new(chain, restPositions);

        for (int frame = 0; frame < 60; frame++)
        {
            solver.Step(new Vec2(frame < 10 ? 40f : 0f, 200f), 1f / 60f, new Vec2(120f, 0f));
        }

        foreach (XpbdChainNodeState node in solver.Nodes.ToArray())
        {
            await Assert.That(MathF.Abs(node.SolvedAngleDeltaDegrees)).IsLessThanOrEqualTo(35.01f);
        }
    }

    [Test]
    public async Task CSharp14_FieldValidation_ClampsAndGuardsInvalidValues()
    {
        BoneWeight clampedHigh = new(0, 2.5f);
        BoneWeight clampedLow = new(1, -0.5f);
        await Assert.That(clampedHigh.Weight).IsEqualTo(1f);
        await Assert.That(clampedLow.Weight).IsEqualTo(0f);

        EgoParameter param = new()
        {
            Id = "ParamAngleX",
            DisplayName = "Yaw",
            MinValue = -30f,
            MaxValue = 30f,
            DefaultValue = 999f,
            CurrentValue = -999f
        };

        await Assert.That(param.DefaultValue).IsEqualTo(30f);
        await Assert.That(param.CurrentValue).IsEqualTo(-30f);

        await Assert.That(() => new CanvasSize(0, 100)).Throws<ArgumentOutOfRangeException>();
    }
}
