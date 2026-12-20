using EgoBone.Core.Math;
using EgoBone.Core.Models;
using EgoBone.Core.Workspace;
using EgoBone.Exporters.Live2D;
using EgoBone.Exporters.Spine;
using EgoBone.Godot;
using Godot;
using SkiaSharp;

namespace EgoBone.Tests;

public sealed class RuntimesAndEndToEndMilestone4Tests
{
    [Test]
    public async Task GodotCoordinateBridge_NegatesYAndRotation_And_PinsBottomEdgeVertices()
    {
        EgoBone.Core.Math.Transform2D egoLocal = new(new Vec2(42f, 125f), 18.5f, new Vec2(1.0f, 1.0f));
        (Vector2 pos, float rotDeg, Vector2 scale) = GodotCoordinateBridge.ToGodotLocalTransform(egoLocal);

        await Assert.That(pos.X).IsEqualTo(42f);
        await Assert.That(pos.Y).IsEqualTo(-125f);
        await Assert.That(rotDeg).IsEqualTo(-18.5f);
        await Assert.That(scale).IsEqualTo(new Vector2(1f, 1f));

        Vec2 roundtrip = GodotCoordinateBridge.GodotToEgoWorld(pos);
        await Assert.That(roundtrip).IsEqualTo(egoLocal.Position);

        // BottomEdgePinned vertex MUST remain anchored with 0.0 vertical displacement
        Vector2 pinnedResult = GodotCoordinateBridge.ApplyParallaxToVertex(
            new Vector2(10f, 0f),
            new Vec2(12f, 9f),
            bottomEdgePinned: true,
            parallaxFactor: 1f);
        await Assert.That(pinnedResult).IsEqualTo(new Vector2(10f, 0f));

        // Unpinned vertex receives negated-Y Godot parallax delta
        Vector2 freeResult = GodotCoordinateBridge.ApplyParallaxToVertex(
            new Vector2(10f, -100f),
            new Vec2(12f, 9f),
            bottomEdgePinned: false,
            parallaxFactor: 1f);
        await Assert.That(freeResult).IsEqualTo(new Vector2(22f, -109f));
    }

    [Test]
    public async Task FullPipeline_EndToEnd_PackEbone_ExportSpine43_And_ExportLive2DPsd()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"egobone_e2e_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string taskDir = Path.Combine(tempDir, "tasks", "hero");
            string rawDir = Path.Combine(taskDir, "raw_layers");
            Directory.CreateDirectory(rawDir);

            // Create synthetic 128x160 full-canvas character + 2 layers
            using (SKBitmap clean = new(new SKImageInfo(128, 160, SKColorType.Rgba8888, SKAlphaType.Premul)))
            using (SKBitmap body = new(new SKImageInfo(128, 160, SKColorType.Rgba8888, SKAlphaType.Premul)))
            using (SKBitmap head = new(new SKImageInfo(128, 160, SKColorType.Rgba8888, SKAlphaType.Premul)))
            {
                using (SKCanvas c = new(body))
                {
                    c.Clear(SKColors.Transparent);
                    using SKPaint p = new() { Color = new SKColor(65, 95, 180, 255) };
                    c.DrawRect(36, 70, 56, 90, p);
                }

                using (SKCanvas c = new(head))
                {
                    c.Clear(SKColors.Transparent);
                    using SKPaint p = new() { Color = new SKColor(250, 220, 200, 255) };
                    c.DrawRect(42, 20, 44, 48, p);
                }

                using (SKCanvas c = new(clean))
                {
                    c.Clear(SKColors.Transparent);
                    c.DrawBitmap(body, 0, 0);
                    c.DrawBitmap(head, 0, 0);
                }

                SaveBitmap(clean, Path.Combine(taskDir, "00_source_clean.png"));
                SaveBitmap(body, Path.Combine(rawDir, "20_body_torso.png"));
                SaveBitmap(head, Path.Combine(rawDir, "40_head_base.png"));
            }

            // 1. Verify layers
            QaVerificationReport qa = RigPipelineService.VerifyLayers(taskDir, 0.96f);
            await Assert.That(qa.Passed).IsTrue();

            // 2. Build rig
            RigOperationResult rig = RigPipelineService.BuildRig(taskDir, "hero");
            await Assert.That(rig.Success).IsTrue();

            // 3. Pack single-file .ebone & inspect
            string ebonePath = Path.Combine(taskDir, "exports", "hero.ebone");
            RigOperationResult pack = RigPipelineService.PackEbone(taskDir, ebonePath, "png");
            await Assert.That(pack.Success).IsTrue();
            await Assert.That(File.Exists(ebonePath)).IsTrue();

            EboneInspectResult inspected = RigPipelineService.InspectEbone(ebonePath);
            await Assert.That(inspected.ChecksumValid).IsTrue();
            await Assert.That(inspected.Has25PoseHeadGrid).IsTrue();
            await Assert.That(inspected.MeshCount).IsEqualTo(2);

            // 4. Export Spine 4.3
            string spineDir = Path.Combine(taskDir, "exports", "spine43");
            SpineExportResult spine = SpineJsonExporter.ExportTaskDirectory(taskDir, SpineDialect.V4_3, spineDir);
            await Assert.That(File.Exists(spine.JsonPath)).IsTrue();
            await Assert.That(File.Exists(spine.AtlasPath)).IsTrue();
            await Assert.That(File.Exists(spine.AtlasImagePath)).IsTrue();
            await Assert.That(spine.PhysicsConstraintCount).IsGreaterThan(0);

            // 5. Export Live2D PSD
            string psdPath = Path.Combine(taskDir, "exports", "hero_live2d.psd");
            int exportedLayers = Live2DPsdWriter.ExportTaskToPsd(taskDir, psdPath);
            await Assert.That(exportedLayers).IsEqualTo(2);
            await Assert.That(File.Exists(psdPath)).IsTrue();
        }
        finally
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private static void SaveBitmap(SKBitmap bmp, string path)
    {
        using SKImage img = SKImage.FromBitmap(bmp);
        using SKData data = img.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path, data.ToArray());
    }
}
