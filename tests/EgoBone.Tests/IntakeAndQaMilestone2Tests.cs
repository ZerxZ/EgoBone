using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using EgoBone.Core.Container;
using EgoBone.Core.Intake;
using EgoBone.Core.Models;
using EgoBone.Core.Pipeline;
using EgoBone.Core.Workspace;
using SkiaSharp;

namespace EgoBone.Tests;

public sealed class IntakeAndQaMilestone2Tests
{
    [Test]
    public async Task PngMetadataSniffer_Parses_NAI5_A1111_And_ComfyUI_Chunks()
    {
        // 1. NovelAI V5 tEXt + zTXt test
        using MemoryStream naiPng = BuildMinimalPngWithChunks(
            ("Software", "NovelAI", false),
            ("Description", "1girl, cat tail, ahoge, cowboy shot, white background", false),
            ("Comment", "{\"prompt\":\"1girl, {cat tail}, ahoge, cowboy shot, white background\",\"uc\":\"lowres, bad anatomy\"}", true));

        PngPromptMetadata naiMeta = PngMetadataSniffer.Sniff(naiPng);
        await Assert.That(naiMeta.SourceGenerator).IsEqualTo("NovelAI");
        await Assert.That(naiMeta.NormalizedTags.Contains("cat tail")).IsTrue();
        await Assert.That(naiMeta.NormalizedTags.Contains("ahoge")).IsTrue();
        await Assert.That(naiMeta.NormalizedTags.Contains("cowboy shot")).IsTrue();
        await Assert.That(naiMeta.NegativePrompt).Contains("bad anatomy");

        // 2. ComfyUI prompt graph
        using MemoryStream comfyPng = BuildMinimalPngWithChunks(
            ("prompt", "{\"6\":{\"inputs\":{\"text\":\"1girl, angel wings, holding sword, upper body\"}}}", false));
        PngPromptMetadata comfyMeta = PngMetadataSniffer.Sniff(comfyPng);
        await Assert.That(comfyMeta.SourceGenerator).IsEqualTo("ComfyUI");
        await Assert.That(comfyMeta.NormalizedTags.Contains("angel wings")).IsTrue();
        await Assert.That(comfyMeta.NormalizedTags.Contains("holding sword")).IsTrue();
    }

    [Test]
    public async Task SourceIntakeAnalyzer_StripsSolidWhiteBackground_PreservesInternalWhites_And_PrunesOptionalLayers()
    {
        string tempDir = CreateTempDir("intake_studio");
        try
        {
            string inputPng = Path.Combine(tempDir, "nai_character.png");
            // Create 128x192 white-studio character touching bottom edge (CowboyShot), with white sclera inside dark outline
            using (SKBitmap bmp = new(new SKImageInfo(128, 192, SKColorType.Rgba8888, SKAlphaType.Unpremul)))
            {
                using SKCanvas canvas = new(bmp);
                canvas.Clear(SKColors.White);
                using SKPaint bodyPaint = new() { Color = new SKColor(90, 110, 200, 255), IsAntialias = false };
                canvas.DrawRect(34, 40, 60, 152, bodyPaint); // reaches bottom border y=192
                // Internal pure white sclera enclosed by character body — MUST survive flood-fill!
                using SKPaint scleraPaint = new() { Color = SKColors.White, IsAntialias = false };
                canvas.DrawRect(54, 65, 20, 12, scleraPaint);

                SavePngWithTextChunk(bmp, inputPng, "Software", "NovelAI", "Description", "1girl, cat tail, cowboy shot, white background");
            }

            TaskPlanManifest manifest = SourceIntakeAnalyzer.AnalyzeAndPlan(inputPng, tempDir, "studio_test");

            await Assert.That(manifest.Background).IsEqualTo(BackgroundType.SolidStudioMatte);
            await Assert.That(manifest.Framing).IsEqualTo(CharacterFramingMode.CowboyShot);
            await Assert.That(manifest.CleanSourcePath).IsNotNull();
            await Assert.That(File.Exists(manifest.CleanSourcePath!)).IsTrue();
            await Assert.That(File.Exists(manifest.HandoffPromptPath)).IsTrue();

            // Verify exterior corner became transparent while internal sclera stayed opaque white
            using SKBitmap clean = SKBitmap.Decode(manifest.CleanSourcePath!);
            await Assert.That(clean.GetPixel(2, 2).Alpha).IsEqualTo((byte)0);
            SKColor scleraPx = clean.GetPixel(64, 70);
            await Assert.That(scleraPx.Alpha).IsEqualTo((byte)255);
            await Assert.That(scleraPx.Red).IsEqualTo((byte)255);

            // Dynamic pruning: "tail" included via prompt tag, "wings" pruned, "leg_l" pruned for CowboyShot
            await Assert.That(manifest.Jobs.Any(j => j.LayerId == "tail")).IsTrue();
            await Assert.That(manifest.Jobs.Any(j => j.LayerId == "wings")).IsFalse();
            await Assert.That(manifest.Jobs.Any(j => j.LayerId == "leg_l")).IsFalse();
            await Assert.That(manifest.PrunedOptionalLayers.Contains("wings")).IsTrue();
        }
        finally
        {
            CleanupTempDir(tempDir);
        }
    }

    [Test]
    public async Task SourceIntakeAnalyzer_ComplexScenicBackground_SchedulesStage0CutoutWithoutGuessing()
    {
        string tempDir = CreateTempDir("intake_scenic");
        try
        {
            string inputPng = Path.Combine(tempDir, "scenic.png");
            using (SKBitmap bmp = new(new SKImageInfo(96, 96, SKColorType.Rgba8888, SKAlphaType.Unpremul)))
            {
                for (int y = 0; y < 96; y++)
                {
                    for (int x = 0; x < 96; x++)
                    {
                        byte r = (byte)((x * 5) % 255);
                        byte g = (byte)((y * 7) % 255);
                        byte b = (byte)(((x + y) * 3) % 255);
                        bmp.SetPixel(x, y, new SKColor(r, g, b, 255));
                    }
                }

                using SKImage img = SKImage.FromBitmap(bmp);
                using SKData data = img.Encode(SKEncodedImageFormat.Png, 100);
                File.WriteAllBytes(inputPng, data.ToArray());
            }

            TaskPlanManifest manifest = SourceIntakeAnalyzer.AnalyzeAndPlan(inputPng, tempDir, "scenic_test");

            await Assert.That(manifest.Background).IsEqualTo(BackgroundType.ComplexScenic);
            await Assert.That(manifest.CleanSourcePath).IsNull();
            await Assert.That(manifest.Jobs.Count).IsGreaterThan(0);
            await Assert.That(manifest.Jobs[0].IsCutoutStage).IsTrue();
            await Assert.That(manifest.Jobs[0].OutputFile).IsEqualTo("00_source_cutout.png");
        }
        finally
        {
            CleanupTempDir(tempDir);
        }
    }

    [Test]
    public async Task LayerQaVerifier_Resamples_GraftsPixels_ComputesSsim_And_CheckpointsRestoreCleanly()
    {
        string tempDir = CreateTempDir("qa_and_cp");
        try
        {
            string taskDir = Path.Combine(tempDir, "tasks", "demo");
            string rawDir = Path.Combine(taskDir, "raw_layers");
            Directory.CreateDirectory(rawDir);

            // Reference clean character: 128x128 with torso + head rectangles
            using (SKBitmap refBmp = new(new SKImageInfo(128, 128, SKColorType.Rgba8888, SKAlphaType.Premul)))
            {
                using SKCanvas c = new(refBmp);
                c.Clear(SKColors.Transparent);
                using SKPaint pBody = new() { Color = new SKColor(70, 120, 210, 255) };
                using SKPaint pHead = new() { Color = new SKColor(245, 210, 190, 255) };
                c.DrawRect(40, 56, 48, 60, pBody);
                c.DrawRect(44, 16, 40, 40, pHead);
                SaveSkBitmap(refBmp, Path.Combine(taskDir, "00_source_clean.png"));
            }

            // Raw layer 1: slightly resolution-drifted (64x64) + slight color shift (should be resampled & pixel-grafted!)
            using (SKBitmap bodyHalf = new(new SKImageInfo(64, 64, SKColorType.Rgba8888, SKAlphaType.Premul)))
            {
                using SKCanvas c = new(bodyHalf);
                c.Clear(SKColors.Transparent);
                using SKPaint pBodyDrifted = new() { Color = new SKColor(75, 125, 205, 253) }; // alpha 253 -> snapped to 255
                c.DrawRect(20, 28, 24, 30, pBodyDrifted);
                SaveSkBitmap(bodyHalf, Path.Combine(rawDir, "20_body_torso.png"));
            }

            // Raw layer 2: head at exact 128x128
            using (SKBitmap headLayer = new(new SKImageInfo(128, 128, SKColorType.Rgba8888, SKAlphaType.Premul)))
            {
                using SKCanvas c = new(headLayer);
                c.Clear(SKColors.Transparent);
                using SKPaint pHead = new() { Color = new SKColor(240, 205, 185, 254) };
                c.DrawRect(44, 16, 40, 40, pHead);
                SaveSkBitmap(headLayer, Path.Combine(rawDir, "40_head_base.png"));
            }

            QaVerificationReport qa = LayerQaVerifier.VerifyTaskDirectory(taskDir, ssimThreshold: 0.96f, enableEccAlignment: true);
            string layerInfo = string.Join(" | ", qa.VerifiedLayers.Select(l =>
                $"{l.LayerFile}(resamp={l.WasResampled},ecc={l.EccConverged}@{l.EccShiftX:F2},{l.EccShiftY:F2},graft={l.GraftedPixels},lssim={l.LayerSsim:F3},bbox={l.OpaqueBounds.X},{l.OpaqueBounds.Y},{l.OpaqueBounds.Width}x{l.OpaqueBounds.Height})"));
            await Assert.That(qa.Passed).IsTrue().Because($"SSIM={qa.OverallSsim:F4} | Layers=[{layerInfo}] | Fails={string.Join("; ", qa.FailedLayers.Select(f => $"{f.LayerFile}:{f.IssueCode}:{f.PixelBbox}"))}");
            await Assert.That(qa.OverallSsim).IsGreaterThanOrEqualTo(0.96f);
            await Assert.That(File.Exists(qa.HeatmapPath)).IsTrue();
            await Assert.That(qa.VerifiedLayers.Any(l => l.WasResampled)).IsTrue();
            await Assert.That(qa.VerifiedLayers.Sum(l => l.GraftedPixels)).IsGreaterThan(0);

            // Build rig -> Edit bone (auto-checkpoint) -> Restore previous checkpoint
            RigOperationResult buildRes = RigPipelineService.BuildRig(taskDir, "qa_demo");
            await Assert.That(buildRes.Success).IsTrue();
            EgoDocument beforeEdit = RigPipelineService.LoadDocument(taskDir);
            float originalHeadRot = beforeEdit.Bones.First(b => b.Id == "head").LocalTransform.RotationDegrees;

            RigOperationResult editRes = RigPipelineService.EditBoneTransform(taskDir, "head", rotationDegrees: 27.5f);
            await Assert.That(editRes.CheckpointId).IsNotNull();
            EgoDocument afterEdit = RigPipelineService.LoadDocument(taskDir);
            await Assert.That(afterEdit.Bones.First(b => b.Id == "head").LocalTransform.RotationDegrees).IsEqualTo(27.5f);

            RigOperationResult restoreRes = RigPipelineService.RestoreCheckpoint(taskDir, editRes.CheckpointId!);
            await Assert.That(restoreRes.Success).IsTrue();
            EgoDocument afterRestore = RigPipelineService.LoadDocument(taskDir);
            await Assert.That(afterRestore.Bones.First(b => b.Id == "head").LocalTransform.RotationDegrees).IsEqualTo(originalHeadRot);
        }
        finally
        {
            CleanupTempDir(tempDir);
        }
    }

    private static MemoryStream BuildMinimalPngWithChunks(params (string Keyword, string Text, bool Compressed)[] textChunks)
    {
        MemoryStream ms = new();
        ms.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        // Minimal 1x1 IHDR
        byte[] ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(0, 4), 1);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4, 4), 1);
        ihdr[8] = 8; // bit depth
        ihdr[9] = 6; // RGBA
        WritePngChunk(ms, "IHDR"u8, ihdr);

        foreach ((string kw, string text, bool compressed) in textChunks)
        {
            byte[] kwBytes = Encoding.Latin1.GetBytes(kw);
            if (!compressed)
            {
                byte[] textBytes = Encoding.Latin1.GetBytes(text);
                byte[] payload = new byte[kwBytes.Length + 1 + textBytes.Length];
                kwBytes.CopyTo(payload, 0);
                payload[kwBytes.Length] = 0;
                textBytes.CopyTo(payload, kwBytes.Length + 1);
                WritePngChunk(ms, "tEXt"u8, payload);
            }
            else
            {
                using MemoryStream compMs = new();
                using (ZLibStream zlib = new(compMs, CompressionLevel.Fastest, leaveOpen: true))
                {
                    byte[] utf8 = Encoding.UTF8.GetBytes(text);
                    zlib.Write(utf8, 0, utf8.Length);
                }

                byte[] compBytes = compMs.ToArray();
                byte[] payload = new byte[kwBytes.Length + 2 + compBytes.Length];
                kwBytes.CopyTo(payload, 0);
                payload[kwBytes.Length] = 0;
                payload[kwBytes.Length + 1] = 0; // zlib method 0
                compBytes.CopyTo(payload, kwBytes.Length + 2);
                WritePngChunk(ms, "zTXt"u8, payload);
            }
        }

        WritePngChunk(ms, "IEND"u8, []);
        ms.Position = 0;
        return ms;
    }

    private static void SavePngWithTextChunk(SKBitmap bmp, string path, string k1, string v1, string k2, string v2)
    {
        using SKImage img = SKImage.FromBitmap(bmp);
        using SKData data = img.Encode(SKEncodedImageFormat.Png, 100);
        byte[] png = data.ToArray();

        // Inject two tEXt chunks right before the final 12-byte IEND chunk
        int iendStart = png.Length - 12;
        using FileStream fs = new(path, FileMode.Create, FileAccess.Write, FileShare.None);
        fs.Write(png, 0, iendStart);
        WriteTextChunk(fs, k1, v1);
        WriteTextChunk(fs, k2, v2);
        fs.Write(png, iendStart, 12);
    }

    private static void WriteTextChunk(Stream s, string kw, string text)
    {
        byte[] kwBytes = Encoding.Latin1.GetBytes(kw);
        byte[] textBytes = Encoding.Latin1.GetBytes(text);
        byte[] payload = new byte[kwBytes.Length + 1 + textBytes.Length];
        kwBytes.CopyTo(payload, 0);
        payload[kwBytes.Length] = 0;
        textBytes.CopyTo(payload, kwBytes.Length + 1);
        WritePngChunk(s, "tEXt"u8, payload);
    }

    private static void WritePngChunk(Stream s, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> lenBuf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(lenBuf, (uint)data.Length);
        s.Write(lenBuf);
        s.Write(type);
        s.Write(data);

        byte[] crcInput = new byte[4 + data.Length];
        type.CopyTo(crcInput);
        data.CopyTo(crcInput.AsSpan(4));
        uint crc = EboneContainer.ComputeCrc32(crcInput);
        Span<byte> crcBuf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBuf, crc);
        s.Write(crcBuf);
    }

    private static void SaveSkBitmap(SKBitmap bmp, string path)
    {
        using SKImage img = SKImage.FromBitmap(bmp);
        using SKData data = img.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path, data.ToArray());
    }

    private static string CreateTempDir(string prefix)
    {
        string path = Path.Combine(Path.GetTempPath(), $"egobone_{prefix}_{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void CleanupTempDir(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch { }
    }
}
