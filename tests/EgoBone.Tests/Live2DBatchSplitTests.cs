using EgoBone.Core.Intake;
using EgoBone.Core.Math;
using EgoBone.Core.Pipeline;
using EgoBone.Core.Rigging;
using SkiaSharp;

namespace EgoBone.Tests;

public sealed class Live2DBatchSplitTests
{
    [Test]
    public async Task CropBoxCalculators_CapLongHairHeadHeight_And_FrameTightEyePass()
    {
        CanvasSize canvas = new(1116, 2000);
        // Simulate waist-length side locks stretching whole-head bbox to height=1100 while width=360
        PixelBbox longHairHead = new(378, 120, 360, 1100);
        PixelBbox headCrop = Live2DBatchSplitToolkit.ComputeCappedHeadCropBox(longHairHead, canvas);

        // Must be square and capped near 1.25 * 360 * 1.28 (~576 px), NOT ballooned to 1100+ px
        await Assert.That(headCrop.Width).IsEqualTo(headCrop.Height);
        await Assert.That(headCrop.Width).IsLessThan(700);
        await Assert.That(headCrop.Y).IsLessThanOrEqualTo(120);

        // Tight eye crop around 180px wide eye pair -> ~252px square so each eye is >400px at 1536
        PixelBbox eyes = new(470, 260, 180, 48);
        PixelBbox eyeCrop = Live2DBatchSplitToolkit.ComputeEyeCropBox(eyes, canvas);
        await Assert.That(eyeCrop.Width).IsEqualTo(eyeCrop.Height);
        await Assert.That(eyeCrop.Width).IsEqualTo(252);
    }

    [Test]
    public async Task FakeCheckerboardDetection_FlagsPaintedGrid_And_AcceptsNativeAlpha()
    {
        // Opaque grey/white 8x8 painted checkerboard
        using SKBitmap fake = new(new SKImageInfo(128, 128, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        Span<byte> px = SourceIntakeAnalyzer.GetPixelSpan(fake);
        for (int y = 0; y < 128; y++)
        {
            for (int x = 0; x < 128; x++)
            {
                bool light = (((x / 8) + (y / 8)) % 2) == 0;
                byte v = light ? (byte)255 : (byte)204;
                int i = ((y * 128) + x) * 4;
                px[i] = v;
                px[i + 1] = v;
                px[i + 2] = v;
                px[i + 3] = 255;
            }
        }

        await Assert.That(Live2DBatchSplitToolkit.DetectFakeCheckerboard(fake)).IsTrue();

        // Native transparent PNG must NOT trigger fake checkerboard
        using SKBitmap native = new(new SKImageInfo(128, 128, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        SourceIntakeAnalyzer.GetPixelSpan(native).Clear();
        await Assert.That(Live2DBatchSplitToolkit.DetectFakeCheckerboard(native)).IsFalse();
    }

    [Test]
    public async Task SplitLeftRight_SplitsAtEmptiestCenterColumn_CleanlySeparatingBothEyes()
    {
        using SKBitmap eyes = new(new SKImageInfo(128, 64, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (SKCanvas c = new(eyes))
        {
            c.Clear(SKColors.Transparent);
            using SKPaint leftPaint = new() { Color = new SKColor(240, 80, 150, 255) };
            using SKPaint rightPaint = new() { Color = new SKColor(245, 190, 50, 255) };
            c.DrawRect(24, 20, 26, 22, leftPaint);  // viewer-left (_R)
            c.DrawRect(78, 20, 26, 22, rightPaint); // viewer-right (_L)
        }

        using SKBitmap unpremul = SourceIntakeAnalyzer.ConvertToRgba8888Unpremul(eyes);
        (SKBitmap viewerLeftR, SKBitmap viewerRightL, int splitX) = Live2DBatchSplitToolkit.SplitLeftRightAtEmptiestColumn(unpremul);
        using (viewerLeftR)
        using (viewerRightL)
        {
            await Assert.That(splitX).IsGreaterThanOrEqualTo(50);
            await Assert.That(splitX).IsLessThanOrEqualTo(78);

            PixelBbox rBounds = SourceIntakeAnalyzer.ComputeSilhouetteMetrics(viewerLeftR, out _, out _);
            PixelBbox lBounds = SourceIntakeAnalyzer.ComputeSilhouetteMetrics(viewerRightL, out _, out _);
            await Assert.That(rBounds.Right).IsLessThanOrEqualTo(splitX);
            await Assert.That(lBounds.X).IsGreaterThanOrEqualTo(splitX);
        }
    }

    [Test]
    public async Task RearHairAudit_DetectsBehindFaceHole_And_RepairsWithShadowUnderlay()
    {
        using SKBitmap facePremul = new(new SKImageInfo(128, 128, SKColorType.Rgba8888, SKAlphaType.Premul));
        using SKBitmap backPremul = new(new SKImageInfo(128, 128, SKColorType.Rgba8888, SKAlphaType.Premul));
        using SKBitmap insertPremul = new(new SKImageInfo(128, 128, SKColorType.Rgba8888, SKAlphaType.Premul));

        using (SKCanvas c = new(facePremul))
        {
            c.Clear(SKColors.Transparent);
            using SKPaint p = new() { Color = new SKColor(250, 220, 205, 255) };
            c.DrawCircle(64, 64, 30, p);
        }

        // Back hair with an intentional face-shaped transparent hole in the middle!
        using (SKCanvas c = new(backPremul))
        {
            c.Clear(SKColors.Transparent);
            using SKPaint hair = new() { Color = new SKColor(110, 95, 210, 255) };
            using SKPaint hole = new() { Color = SKColors.Transparent, BlendMode = SKBlendMode.Clear };
            c.DrawRect(20, 20, 88, 96, hair);
            c.DrawCircle(64, 64, 24, hole);
        }

        // P3 shadowed rear insert covering the face interior
        using (SKCanvas c = new(insertPremul))
        {
            c.Clear(SKColors.Transparent);
            using SKPaint shadow = new() { Color = new SKColor(72, 62, 150, 255) };
            c.DrawCircle(64, 64, 34, shadow);
        }

        using SKBitmap face = SourceIntakeAnalyzer.ConvertToRgba8888Unpremul(facePremul);
        using SKBitmap back = SourceIntakeAnalyzer.ConvertToRgba8888Unpremul(backPremul);
        using SKBitmap insert = SourceIntakeAnalyzer.ConvertToRgba8888Unpremul(insertPremul);

        RearHairAuditResult beforeRepair = Live2DBatchSplitToolkit.AuditAndRepairRearHairCoverage(back, face);
        await Assert.That(beforeRepair.Passed).IsFalse();
        await Assert.That(beforeRepair.MissingRearPixelsBefore).IsGreaterThan(500);

        RearHairAuditResult afterRepair = Live2DBatchSplitToolkit.AuditAndRepairRearHairCoverage(back, face, insert);
        await Assert.That(afterRepair.Passed).IsTrue();
        await Assert.That(afterRepair.UsedUnderlayInsert).IsTrue();
        await Assert.That(afterRepair.MissingRearPixelsAfter).IsEqualTo(0);
    }

    [Test]
    public async Task Live2DBezierDeformer_And_AlphaBleed_WorkDeterministically()
    {
        // Zero control-point deltas -> exact zero displacement
        Vec2[] deltas = new Vec2[16];
        Vec2 zero = Live2DBezierDeformer.EvaluateSurfaceOffset4x4(deltas, 0.5f, 0.5f);
        await Assert.That(zero).IsEqualTo(Vec2.Zero);

        // Uniform shift across all 16 control points -> partition of unity produces exact shift
        for (int i = 0; i < 16; i++) deltas[i] = new Vec2(12f, -7f);
        Vec2 shifted = Live2DBezierDeformer.EvaluateSurfaceOffset4x4(deltas, 0.37f, 0.73f);
        await Assert.That(MathF.Abs(shifted.X - 12f)).IsLessThan(1e-4f);
        await Assert.That(MathF.Abs(shifted.Y - (-7f))).IsLessThan(1e-4f);

        // 1D Bezier path deformer at midpoint of symmetric arch
        Vec2 arch = Live2DBezierDeformer.EvaluatePathOffset1D(
            new Vec2(0f, 0f), new Vec2(0f, 10f), new Vec2(0f, 10f), new Vec2(0f, 0f), 0.5f);
        await Assert.That(MathF.Abs(arch.Y - 7.5f)).IsLessThan(1e-4f);

        // RGB Alpha Bleed fills transparent neighbors with edge RGB while keeping alpha == 0
        using SKBitmap bmp = new(new SKImageInfo(16, 16, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        int filled;
        byte neighborR;
        byte neighborA;
        {
            Span<byte> px = SourceIntakeAnalyzer.GetPixelSpan(bmp);
            px.Clear();
            int center = ((8 * 16) + 8) * 4;
            px[center] = 200; px[center + 1] = 100; px[center + 2] = 50; px[center + 3] = 255;

            filled = AlphaBleedProcessor.ExpandTransparentRgb(bmp, radius: 2);
            int neighbor = ((8 * 16) + 9) * 4;
            neighborR = px[neighbor];
            neighborA = px[neighbor + 3];
        }

        await Assert.That(filled).IsGreaterThan(0);
        await Assert.That(neighborR).IsEqualTo((byte)200);
        await Assert.That(neighborA).IsEqualTo((byte)0);
    }
}
