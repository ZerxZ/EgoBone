using System.Text.Json;
using EgoBone.Core.Math;
using EgoBone.Core.Models;
using EgoBone.Core.Pipeline;
using EgoBone.Core.Rigging;
using EgoBone.Exporters.Live2D;
using EgoBone.Exporters.Spine;
using EgoBone.Live2D.CubismInterop;

namespace EgoBone.Tests;

public sealed class ExportersAndInteropMilestone3Tests
{
    [Test]
    public async Task SpineJsonExporter_EmitsExactDialectSchemas_For_3_8_4_1_4_2_And_4_3()
    {
        EgoDocument doc = CreateSampleRigDocument();

        // Spine 3.8.99: rotate uses "angle", Bezier uses scalar "curve" + c2/c3/c4, NO physics block
        using (JsonDocument j38 = JsonDocument.Parse(SpineJsonExporter.SerializeToString(doc, SpineDialect.V3_8)))
        {
            JsonElement root = j38.RootElement;
            await Assert.That(root.GetProperty("skeleton").GetProperty("spine").GetString()).IsEqualTo("3.8.99");
            await Assert.That(root.TryGetProperty("physics", out _)).IsFalse();
            await Assert.That(root.TryGetProperty("constraints", out _)).IsFalse();

            JsonElement kf0 = root.GetProperty("animations").GetProperty("idle").GetProperty("bones").GetProperty("head").GetProperty("rotate")[0];
            await Assert.That(kf0.TryGetProperty("angle", out _)).IsTrue();
            await Assert.That(kf0.TryGetProperty("value", out _)).IsFalse();
            await Assert.That(kf0.GetProperty("curve").ValueKind).IsEqualTo(JsonValueKind.Number);
            await Assert.That(kf0.TryGetProperty("c2", out _)).IsTrue();
            await Assert.That(kf0.TryGetProperty("c3", out _)).IsTrue();
            await Assert.That(kf0.TryGetProperty("c4", out _)).IsTrue();
        }

        // Spine 4.1.24: rotate uses "value", Bezier uses 4-float array "curve", NO physics block
        using (JsonDocument j41 = JsonDocument.Parse(SpineJsonExporter.SerializeToString(doc, SpineDialect.V4_1)))
        {
            JsonElement root = j41.RootElement;
            await Assert.That(root.GetProperty("skeleton").GetProperty("spine").GetString()).IsEqualTo("4.1.24");
            await Assert.That(root.TryGetProperty("physics", out _)).IsFalse();
            await Assert.That(root.TryGetProperty("constraints", out _)).IsFalse();

            JsonElement kf0 = root.GetProperty("animations").GetProperty("idle").GetProperty("bones").GetProperty("head").GetProperty("rotate")[0];
            await Assert.That(kf0.TryGetProperty("value", out _)).IsTrue();
            await Assert.That(kf0.TryGetProperty("angle", out _)).IsFalse();
            await Assert.That(kf0.GetProperty("curve").ValueKind).IsEqualTo(JsonValueKind.Array);
            await Assert.That(kf0.GetProperty("curve").GetArrayLength()).IsEqualTo(4);
        }

        // Spine 4.2.43: top-level "physics" array with "order"
        using (JsonDocument j42 = JsonDocument.Parse(SpineJsonExporter.SerializeToString(doc, SpineDialect.V4_2)))
        {
            JsonElement root = j42.RootElement;
            await Assert.That(root.GetProperty("skeleton").GetProperty("spine").GetString()).IsEqualTo("4.2.43");
            await Assert.That(root.TryGetProperty("physics", out JsonElement physics)).IsTrue();
            await Assert.That(physics.GetArrayLength()).IsEqualTo(1);
            await Assert.That(physics[0].GetProperty("order").GetInt32()).IsEqualTo(0);
            await Assert.That(physics[0].GetProperty("bone").GetString()).IsEqualTo("hair_back");
            await Assert.That(root.TryGetProperty("constraints", out _)).IsFalse();
        }

        // Spine 4.3.00: unified ordered "constraints" array with "type": "physics"
        using (JsonDocument j43 = JsonDocument.Parse(SpineJsonExporter.SerializeToString(doc, SpineDialect.V4_3)))
        {
            JsonElement root = j43.RootElement;
            await Assert.That(root.GetProperty("skeleton").GetProperty("spine").GetString()).IsEqualTo("4.3.00");
            await Assert.That(root.TryGetProperty("physics", out _)).IsFalse();
            await Assert.That(root.TryGetProperty("constraints", out JsonElement constraints)).IsTrue();
            await Assert.That(constraints.GetArrayLength()).IsEqualTo(1);
            await Assert.That(constraints[0].GetProperty("type").GetString()).IsEqualTo("physics");
            await Assert.That(constraints[0].GetProperty("bone").GetString()).IsEqualTo("hair_back");
        }
    }

    [Test]
    public async Task Live2DPsdWriter_And_PsdImporter_Roundtrip_PreservesFoldersAndPixels()
    {
        CanvasSize canvas = new(64, 64);

        byte[] bodyPixels = CreateSolidRgbaBlock(24, 24, 50, 100, 220, 255);
        byte[] eyePixels = CreateSolidRgbaBlock(8, 6, 255, 80, 140, 255);

        List<PsdExportLayer> layers =
        [
            new() { Name = "body_torso", FolderGroup = "Body", Top = 28, Left = 20, Width = 24, Height = 24, RgbaPixels = bodyPixels },
            new() { Name = "eye_l_iris", FolderGroup = "Eyes", Top = 14, Left = 24, Width = 8, Height = 6, RgbaPixels = eyePixels }
        ];

        using MemoryStream psdStream = new();
        Live2DPsdWriter.Write(psdStream, canvas, layers, groupByFolder: true);

        byte[] raw = psdStream.ToArray();
        await Assert.That(raw[0]).IsEqualTo((byte)'8');
        await Assert.That(raw[1]).IsEqualTo((byte)'B');
        await Assert.That(raw[2]).IsEqualTo((byte)'P');
        await Assert.That(raw[3]).IsEqualTo((byte)'S');

        psdStream.Position = 0;
        ImportedPsdDocument imported = PsdImporter.Read(psdStream);

        await Assert.That(imported.Canvas).IsEqualTo(canvas);

        ImportedPsdLayer? importedBody = imported.Layers.FirstOrDefault(l => l.Name == "body_torso");
        ImportedPsdLayer? importedEye = imported.Layers.FirstOrDefault(l => l.Name == "eye_l_iris");

        await Assert.That(importedBody).IsNotNull();
        await Assert.That(importedEye).IsNotNull();
        await Assert.That(importedBody!.FolderPath).IsEqualTo("Body");
        await Assert.That(importedEye!.FolderPath).IsEqualTo("Eyes");
        await Assert.That(importedBody.RgbaPixels!.SequenceEqual(bodyPixels)).IsTrue();
        await Assert.That(importedEye.RgbaPixels!.SequenceEqual(eyePixels)).IsTrue();
    }

    [Test]
    public async Task CubismInterop_Enforces64And16ByteAlignment_And_DegradesGracefullyWithoutProprietaryDll()
    {
        using AlignedNativeBuffer mocBuf = AlignedNativeBuffer.AllocateMoc(new byte[128]);
        using AlignedNativeBuffer modelBuf = AlignedNativeBuffer.AllocateModel(256);

        await Assert.That(mocBuf.IsAligned).IsTrue();
        await Assert.That((nuint)mocBuf.Address % 64).IsEqualTo((nuint)0);
        await Assert.That(modelBuf.IsAligned).IsTrue();
        await Assert.That((nuint)modelBuf.Address % 16).IsEqualTo((nuint)0);

        // No proprietary Live2DCubismCore binary is bundled in Git -> must degrade gracefully
        CubismProbeResult probe = CubismRuntimeHost.Probe(Path.Combine(Path.GetTempPath(), "nonexistent_cubism.dll"));
        await Assert.That(probe.IsAvailable).IsFalse();
        await Assert.That(probe.StatusMessage).Contains("degrades gracefully");

        // Parameter pipeline evaluates blink, breath, and 5-vowel lip-sync deterministically
        CubismParameterPipeline pipeline = new();
        Dictionary<string, float> parms = new(StringComparer.Ordinal) { ["VowelA"] = 0.8f, ["VowelI"] = 0.2f };
        pipeline.Evaluate(parms, 0.016f);
        await Assert.That(parms["ParamMouthOpenY"]).IsGreaterThan(0.7f);
        await Assert.That(parms.ContainsKey("ParamBreath")).IsTrue();
    }

    private static EgoDocument CreateSampleRigDocument()
    {
        return new EgoDocument
        {
            Name = "dialect_test",
            Canvas = new CanvasSize(512, 768),
            Framing = CharacterFramingMode.FullBody,
            RootOriginImagePx = new Vec2(256f, 768f),
            Bones = BlendShapePresets.CreateFramingAwareSkeleton(
                CharacterFramingMode.FullBody,
                new PixelBbox(128, 64, 256, 680),
                new Vec2(256f, 744f)),
            Slots =
            [
                new() { Id = "body_torso", Name = "body_torso", BoneId = "body", AttachmentName = "body_torso_mesh", ZOrder = 10, FolderGroup = "Body" }
            ],
            Meshes =
            [
                MeshBuilder.BuildGridTriangulatedMesh(
                    "body_torso_mesh",
                    "body_torso",
                    new PixelBbox(180, 220, 150, 260),
                    new AtlasRegion(0, 0, 150, 260),
                    new CanvasSize(512, 512),
                    new CanvasSize(512, 768),
                    new Vec2(256f, 744f),
                    CharacterFramingMode.FullBody,
                    primaryBoneIndex: 2,
                    gridColumns: 2,
                    gridRows: 2)
            ],
            Springs =
            [
                new()
                {
                    Id = "spring_hair_back",
                    Name = "Back Hair",
                    BoneIds = ["head", "hair_back"],
                    Stiffness = 6f,
                    Damping = 0.85f,
                    MaxAngleDegrees = 35f
                }
            ],
            Animations =
            [
                new()
                {
                    Name = "idle",
                    DurationSeconds = 2f,
                    Loop = true,
                    Timelines =
                    [
                        new()
                        {
                            TargetId = "head",
                            TargetType = EgoTimelineTarget.Rotate,
                            Keyframes =
                            [
                                new() { TimeSeconds = 0f, ValueX = -2.5f, Curve = EgoCurveType.Bezier, BezierHandles = [0.25f, 0f, 0.75f, 1f] },
                                new() { TimeSeconds = 1f, ValueX = 2.5f, Curve = EgoCurveType.Linear }
                            ]
                        }
                    ]
                }
            ]
        };
    }

    private static byte[] CreateSolidRgbaBlock(int w, int h, byte r, byte g, byte b, byte a)
    {
        byte[] data = new byte[w * h * 4];
        for (int i = 0; i < data.Length; i += 4)
        {
            data[i] = r;
            data[i + 1] = g;
            data[i + 2] = b;
            data[i + 3] = a;
        }

        return data;
    }
}
