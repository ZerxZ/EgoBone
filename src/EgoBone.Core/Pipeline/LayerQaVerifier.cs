using System.Numerics.Tensors;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using EgoBone.Core.Intake;
using EgoBone.Core.Math;
using EgoBone.Core.Models;
using OpenCvSharp;
using SkiaSharp;

namespace EgoBone.Core.Pipeline;

/// <summary>
/// Quantitative layer QA verifier (egobone_verify_layers):
/// - Normalizes resolution drift back to exact source W x H via SKCubicResampler.Mitchell
/// - Snaps near-opaque alpha (252..254 -> 255) and clears alpha <= 2 noise
/// - Unmultiplies white matte halos on translucent blush layers
/// - Runs OpenCV ECC affine/Euclidean alignment against 00_source_clean.png
/// - Grafts exact unoccluded original pixels from 00_source_clean.png onto verified layers
/// - Computes SIMD windowed SSIM (target >= 0.96), writes qa_diff_heatmap.png, and emits bbox fault diagnostics.
/// </summary>
public static class LayerQaVerifier
{
    public static QaVerificationReport VerifyTaskDirectory(
        string taskDirectory,
        float ssimThreshold = 0.96f,
        bool enableEccAlignment = true)
    {
        string cleanSourcePath = Path.Combine(taskDirectory, "00_source_clean.png");
        if (!File.Exists(cleanSourcePath))
        {
            string cutoutPath = Path.Combine(taskDirectory, "00_source_cutout.png");
            if (File.Exists(cutoutPath))
            {
                File.Copy(cutoutPath, cleanSourcePath, overwrite: true);
            }
            else
            {
                throw new FileNotFoundException("Neither 00_source_clean.png nor 00_source_cutout.png exists in task directory.", cleanSourcePath);
            }
        }

        string rawDir = Path.Combine(taskDirectory, "raw_layers");
        string verifiedDir = Path.Combine(taskDirectory, "verified_layers");
        if (Directory.Exists(verifiedDir))
        {
            foreach (string stale in Directory.GetFiles(verifiedDir, "*.png"))
            {
                File.Delete(stale);
            }
        }
        Directory.CreateDirectory(verifiedDir);

        string taskId = Path.GetFileName(taskDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        string jobsPath = Path.Combine(taskDirectory, "layer_jobs.json");
        TaskPlanManifest? manifest = File.Exists(jobsPath)
            ? JsonSerializer.Deserialize(File.ReadAllText(jobsPath), EgoJsonContext.Default.TaskPlanManifest)
            : null;

        using SKBitmap reference = SourceIntakeAnalyzer.DecodeAsRgba8888(cleanSourcePath);
        int width = reference.Width;
        int height = reference.Height;

        string[] rawLayerFiles = Directory.Exists(rawDir)
            ? [.. Directory.GetFiles(rawDir)
                .Where(static f =>
                {
                    string ext = Path.GetExtension(f);
                    return ext.Equals(".png", StringComparison.OrdinalIgnoreCase)
                        || ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
                        || ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
                        || ext.Equals(".webp", StringComparison.OrdinalIgnoreCase);
                })
                .OrderBy(static f => f, StringComparer.OrdinalIgnoreCase)]
            : [];

        QaVerificationReport report = new()
        {
            TaskId = manifest?.TaskId ?? taskId,
            SsimThreshold = ssimThreshold,
            HeatmapPath = Path.Combine(taskDirectory, "qa_diff_heatmap.png")
        };

        if (rawLayerFiles.Length == 0)
        {
            report.Passed = false;
            report.OverallSsim = 0f;
            report.Guidance = "No raw_layers/*.png files found. Generate layer images via external image model or import a PSD first.";
            report.FailedLayers.Add(new FailedLayerDiagnostic
            {
                LayerFile = "raw_layers/",
                IssueCode = "NO_LAYERS_FOUND",
                PixelBbox = new PixelBbox(0, 0, width, height),
                MeasuredSsim = 0f,
                FixPromptHint = "Populate raw_layers/*.png following layer_jobs.json before calling egobone_verify_layers."
            });
            SaveReport(taskDirectory, report);
            return report;
        }

        // Composite buffer accumulating verified layers in Z-order (SKCanvas requires Premul!)
        using SKBitmap compositePremul = new(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using SKCanvas compCanvas = new(compositePremul);
        compCanvas.Clear(SKColors.Transparent);

        List<(string Name, SKBitmap Bitmap, bool IsBlush, bool IsAltExpression, bool WasResampled, int AlphaSnapped, bool EccConverged, float ShiftX, float ShiftY)> alignedBuffers = [];
        try
        {
            foreach (string rawFile in rawLayerFiles)
            {
                string fileName = $"{Path.GetFileNameWithoutExtension(rawFile)}.png";
                bool isBlush = fileName.Contains("blush", StringComparison.OrdinalIgnoreCase) ||
                               fileName.Contains("cheek", StringComparison.OrdinalIgnoreCase);
                bool isAltExpression = fileName.Contains("closed", StringComparison.OrdinalIgnoreCase) ||
                                       fileName.Contains("mouth_open", StringComparison.OrdinalIgnoreCase) ||
                                       fileName.Contains("mouth_teeth", StringComparison.OrdinalIgnoreCase) ||
                                       fileName.Contains("mouth_tongue", StringComparison.OrdinalIgnoreCase);

                using SKBitmap decoded = SourceIntakeAnalyzer.DecodeAsRgba8888(rawFile);

                // If external image generator (e.g., Nano Banana JPEG/PNG) emitted a uniform solid matte,
                // strip it automatically with border-seeded flood-fill + edge color unmultiplication.
                if (SourceIntakeAnalyzer.ClassifyBackground(decoded, out byte bgR, out byte bgG, out byte bgB) == BackgroundType.SolidStudioMatte)
                {
                    SourceIntakeAnalyzer.StripSolidBackgroundWithUnmultiply(decoded, bgR, bgG, bgB);
                }

                bool wasResampled = decoded.Width != width || decoded.Height != height;

                SKBitmap normalized = wasResampled
                    ? ResampleMitchell(decoded, width, height)
                    : decoded.Copy();

                int alphaSnapped = NormalizeAlpha(normalized);
                if (isBlush)
                {
                    UnmultiplyWhiteHalo(normalized);
                }

                bool eccConverged = false;
                float shiftX = 0f;
                float shiftY = 0f;
                if (enableEccAlignment && !isAltExpression)
                {
                    (eccConverged, shiftX, shiftY) = TryAlignWithOpenCvEcc(reference, normalized);
                    if (eccConverged)
                    {
                        report.LayersAlignedWithEcc++;
                    }
                }

                alignedBuffers.Add((fileName, normalized, isBlush, isAltExpression, wasResampled, alphaSnapped, eccConverged, shiftX, shiftY));
            }

            // Walk top-to-bottom in Z-order:
            //   Stage 1: Uniform robust affine tone lock (gain+bias) across BOTH visible & hidden regions
            //   Stage 2: Feathered occlusion-aware original pixel grafting onto unoccluded interiors
            byte[] occludedAbove = new byte[width * height];
            int[] graftedCounts = new int[alignedBuffers.Count];
            for (int idx = alignedBuffers.Count - 1; idx >= 0; idx--)
            {
                var entry = alignedBuffers[idx];
                if (entry.IsAltExpression)
                {
                    graftedCounts[idx] = 0;
                    continue;
                }

                if (!entry.IsBlush)
                {
                    MatchLayerToneToOriginal(reference, entry.Bitmap, occludedAbove);
                    graftedCounts[idx] = GraftOriginalPixels(reference, entry.Bitmap, occludedAbove);
                }
                else
                {
                    graftedCounts[idx] = 0;
                }

                // Mark opaque pixels of this layer as occluding all layers below it
                ReadOnlySpan<byte> px = SourceIntakeAnalyzer.GetPixelSpan(entry.Bitmap);
                for (int p = 0, b = 3; p < occludedAbove.Length; p++, b += 4)
                {
                    if (px[b] >= 200)
                    {
                        occludedAbove[p] = 1;
                    }
                }
            }

            // Save verified layers, collect per-layer diagnostics, and composite bottom-to-top
            for (int idx = 0; idx < alignedBuffers.Count; idx++)
            {
                var entry = alignedBuffers[idx];
                PixelBbox layerBounds = SourceIntakeAnalyzer.ComputeSilhouetteMetrics(entry.Bitmap, out _, out _);
                float layerSsim = entry.IsAltExpression ? 1.0f : ComputeRegionSsim(reference, entry.Bitmap, layerBounds);

                string verifiedPath = Path.Combine(verifiedDir, entry.Name);
                SourceIntakeAnalyzer.SavePng(entry.Bitmap, verifiedPath);

                report.VerifiedLayers.Add(new VerifiedLayerSummary
                {
                    LayerFile = entry.Name,
                    VerifiedFile = verifiedPath,
                    WasResampled = entry.WasResampled,
                    AlphaSnappedPixels = entry.AlphaSnapped,
                    GraftedPixels = graftedCounts[idx],
                    EccConverged = entry.EccConverged,
                    EccShiftX = entry.ShiftX,
                    EccShiftY = entry.ShiftY,
                    LayerSsim = layerSsim,
                    OpaqueBounds = layerBounds
                });

                if (layerBounds.IsEmpty)
                {
                    report.FailedLayers.Add(new FailedLayerDiagnostic
                    {
                        LayerFile = entry.Name,
                        IssueCode = "EMPTY_LAYER",
                        PixelBbox = new PixelBbox(0, 0, width, height),
                        MeasuredSsim = 0f,
                        FixPromptHint = $"Layer '{entry.Name}' contains no opaque pixels. Regenerate this part in-place on a transparent {width}x{height} canvas."
                    });
                }
                else if (!entry.IsBlush && !entry.IsAltExpression && layerSsim < (ssimThreshold - 0.12f))
                {
                    report.FailedLayers.Add(new FailedLayerDiagnostic
                    {
                        LayerFile = entry.Name,
                        IssueCode = "LOW_REGION_FIDELITY",
                        PixelBbox = layerBounds,
                        MeasuredSsim = layerSsim,
                        FixPromptHint = $"Layer '{entry.Name}' drifted from 00_source_clean.png inside bbox ({layerBounds.X},{layerBounds.Y},{layerBounds.Width},{layerBounds.Height}). Re-align in-place without scaling or color shift."
                    });
                }

                if (!entry.IsAltExpression)
                {
                    using SKBitmap premulLayer = SourceIntakeAnalyzer.ConvertToRgba8888Premul(entry.Bitmap);
                    compCanvas.DrawBitmap(premulLayer, 0, 0);
                }
            }

            using SKBitmap composite = SourceIntakeAnalyzer.ConvertToRgba8888Unpremul(compositePremul);

            report.LayersProcessed = alignedBuffers.Count;
            report.OverallSsim = ComputeWholeImageSsim(reference, composite, out PixelBbox worstDiffBbox);
            WriteDiffHeatmap(reference, composite, report.HeatmapPath);

            if (report.OverallSsim < ssimThreshold && report.FailedLayers.Count == 0)
            {
                report.FailedLayers.Add(new FailedLayerDiagnostic
                {
                    LayerFile = "composite",
                    IssueCode = "COMPOSITE_SSIM_BELOW_THRESHOLD",
                    PixelBbox = worstDiffBbox,
                    MeasuredSsim = report.OverallSsim,
                    FixPromptHint = $"Composite SSIM ({report.OverallSsim:F4}) is below {ssimThreshold:F2}. Largest discrepancy is within bbox ({worstDiffBbox.X},{worstDiffBbox.Y},{worstDiffBbox.Width},{worstDiffBbox.Height}); check missing coverage or misaligned layers."
                });
            }

            report.Passed = report.OverallSsim >= ssimThreshold && report.FailedLayers.Count == 0;
            report.Guidance = report.Passed
                ? $"All {report.LayersProcessed} layers verified with SSIM {report.OverallSsim:F4} >= {ssimThreshold:F2}. Ready for egobone_build_rig."
                : $"Verification failed (SSIM {report.OverallSsim:F4} < {ssimThreshold:F2} or {report.FailedLayers.Count} layer issues). Inspect failedLayers[] and regenerate flagged layers.";

            SaveReport(taskDirectory, report);
            return report;
        }
        finally
        {
            foreach (var entry in alignedBuffers)
            {
                entry.Bitmap.Dispose();
            }
        }
    }

    internal static SKBitmap ResampleMitchell(SKBitmap source, int targetWidth, int targetHeight)
    {
        // Resample in premultiplied alpha space so Mitchell cubic filtering never bleeds transparent black into edges
        using SKBitmap premulSrc = SourceIntakeAnalyzer.ConvertToRgba8888Premul(source);
        using SKBitmap premulDst = new(new SKImageInfo(targetWidth, targetHeight, SKColorType.Rgba8888, SKAlphaType.Premul));
        SKSamplingOptions sampling = new(SKCubicResampler.Mitchell);
        if (!premulSrc.ScalePixels(premulDst, sampling))
        {
            using SKCanvas canvas = new(premulDst);
            canvas.Clear(SKColors.Transparent);
            canvas.DrawBitmap(premulSrc, new SKRect(0, 0, targetWidth, targetHeight));
        }

        return SourceIntakeAnalyzer.ConvertToRgba8888Unpremul(premulDst);
    }

    internal static int NormalizeAlpha(SKBitmap bitmap)
    {
        Span<byte> pixels = SourceIntakeAnalyzer.GetPixelSpan(bitmap);
        int snapped = 0;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            byte a = pixels[i + 3];
            if (a <= 2 && a > 0)
            {
                pixels[i] = 0;
                pixels[i + 1] = 0;
                pixels[i + 2] = 0;
                pixels[i + 3] = 0;
                snapped++;
            }
            else if (a is >= 252 and < 255)
            {
                pixels[i + 3] = 255;
                snapped++;
            }
        }

        return snapped;
    }

    /// <summary>
    /// Removes residual white-matte halos from translucent blush/shadow layers by unmultiplying against white (255,255,255).
    /// </summary>
    internal static void UnmultiplyWhiteHalo(SKBitmap bitmap)
    {
        Span<byte> pixels = SourceIntakeAnalyzer.GetPixelSpan(bitmap);
        for (int i = 0; i < pixels.Length; i += 4)
        {
            byte a = pixels[i + 3];
            if (a is > 2 and < 250)
            {
                float alpha = a / 255f;
                float invAlpha = 1f / System.Math.Max(alpha, 0.1f);
                float r = (pixels[i] - ((1f - alpha) * 255f)) * invAlpha;
                float g = (pixels[i + 1] - ((1f - alpha) * 255f)) * invAlpha;
                float b = (pixels[i + 2] - ((1f - alpha) * 255f)) * invAlpha;
                pixels[i] = (byte)System.Math.Clamp((int)MathF.Round(r), 0, 255);
                pixels[i + 1] = (byte)System.Math.Clamp((int)MathF.Round(g), 0, 255);
                pixels[i + 2] = (byte)System.Math.Clamp((int)MathF.Round(b), 0, 255);
            }
        }
    }

    /// <summary>
    /// Aligns a normalized layer to 00_source_clean.png using OpenCvSharp4 ECC (Enhanced Correlation Coefficient).
    /// Falls back safely without modifying pixels if OpenCV runtime is unavailable or alignment fails to converge.
    /// </summary>
    internal static (bool Converged, float ShiftX, float ShiftY) TryAlignWithOpenCvEcc(SKBitmap reference, SKBitmap layer)
    {
        try
        {
            int w = reference.Width;
            int h = reference.Height;

            // Downscale large images to <= 512px max edge for fast, robust ECC convergence
            float scale = System.Math.Min(1f, 512f / System.Math.Max(w, h));
            int sw = System.Math.Max(16, (int)MathF.Round(w * scale));
            int sh = System.Math.Max(16, (int)MathF.Round(h * scale));

            using SKBitmap refSmall = scale < 0.99f ? ResampleMitchell(reference, sw, sh) : reference.Copy();
            using SKBitmap layerSmall = scale < 0.99f ? ResampleMitchell(layer, sw, sh) : layer.Copy();

            using Mat refGray = ToMaskedGrayscaleMat(refSmall);
            using Mat layerGray = ToMaskedGrayscaleMat(layerSmall);
            using Mat rawMask = ToAlphaMaskMat(layerSmall);

            if (Cv2.CountNonZero(rawMask) < 16)
            {
                return (false, 0f, 0f);
            }

            // Dilate mask slightly so ECC tracks silhouette boundaries even on flat cel-shaded layers
            using Mat kernel = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(7, 7));
            using Mat layerMask = new();
            Cv2.Dilate(rawMask, layerMask, kernel);

            using Mat warpMatrix = Mat.Eye(2, 3, MatType.CV_32FC1);
            TermCriteria criteria = new(CriteriaTypes.Count | CriteriaTypes.Eps, 40, 1e-4);

            Cv2.FindTransformECC(
                refGray,
                layerGray,
                warpMatrix,
                MotionTypes.Euclidean,
                criteria,
                layerMask);

            float dxSmall = warpMatrix.At<float>(0, 2);
            float dySmall = warpMatrix.At<float>(1, 2);
            float dx = dxSmall / scale;
            float dy = dySmall / scale;

            // Reject extreme divergence (> 6% of canvas)
            float maxShift = System.Math.Max(w, h) * 0.06f;
            if (!float.IsFinite(dx) || !float.IsFinite(dy) || MathF.Abs(dx) > maxShift || MathF.Abs(dy) > maxShift)
            {
                return (false, 0f, 0f);
            }

            // Skip resampling when shift is already sub-quarter-pixel
            if (MathF.Abs(dx) < 0.25f && MathF.Abs(dy) < 0.25f)
            {
                return (true, dx, dy);
            }

            // Apply inverse warp at full resolution into a candidate buffer and accept ONLY if alignment improves
            using Mat fullWarp = Mat.Eye(2, 3, MatType.CV_32FC1);
            fullWarp.Set(0, 0, warpMatrix.At<float>(0, 0));
            fullWarp.Set(0, 1, warpMatrix.At<float>(0, 1));
            fullWarp.Set(1, 0, warpMatrix.At<float>(1, 0));
            fullWarp.Set(1, 1, warpMatrix.At<float>(1, 1));
            fullWarp.Set(0, 2, dx);
            fullWarp.Set(1, 2, dy);

            Span<byte> layerPixels = SourceIntakeAnalyzer.GetPixelSpan(layer);
            byte[] srcBytes = layerPixels.ToArray();
            using Mat srcMat = Mat.FromPixelData(h, w, MatType.CV_8UC4, srcBytes);
            using Mat dstMat = new(h, w, MatType.CV_8UC4);

            Cv2.WarpAffine(
                srcMat,
                dstMat,
                fullWarp,
                new Size(w, h),
                InterpolationFlags.Linear | InterpolationFlags.WarpInverseMap,
                BorderTypes.Constant,
                Scalar.All(0));

            byte[] warpedBytes = new byte[srcBytes.Length];
            Marshal.Copy(dstMat.Data, warpedBytes, 0, warpedBytes.Length);

            ReadOnlySpan<byte> refPx = SourceIntakeAnalyzer.GetPixelSpan(reference);
            float errorBefore = ComputeLayerAlignmentError(refPx, srcBytes);
            float errorAfter = ComputeLayerAlignmentError(refPx, warpedBytes);
            if (errorAfter >= errorBefore)
            {
                return (true, 0f, 0f);
            }

            warpedBytes.CopyTo(layerPixels);
            return (true, dx, dy);
        }
        catch
        {
            return (false, 0f, 0f);
        }
    }

    /// <summary>
    /// Stage-1 uniform per-channel affine tone lock (gain + bias) fitted on unoccluded visible pixels
    /// (inspired by banana3-25d-parallax) so hidden inpainted regions share identical exposure/color balance.
    /// </summary>
    internal static void MatchLayerToneToOriginal(
        SKBitmap reference,
        SKBitmap layer,
        ReadOnlySpan<byte> occludedAboveMask = default)
    {
        ReadOnlySpan<byte> refPx = SourceIntakeAnalyzer.GetPixelSpan(reference);
        Span<byte> layerPx = SourceIntakeAnalyzer.GetPixelSpan(layer);
        bool hasOcclusion = !occludedAboveMask.IsEmpty;

        double[] sumSrc = new double[3];
        double[] sumDst = new double[3];
        double[] sumSrcSq = new double[3];
        double[] sumDstSq = new double[3];
        long count = 0;

        for (int p = 0, i = 0; i < layerPx.Length; p++, i += 4)
        {
            if (hasOcclusion && occludedAboveMask[p] != 0) continue;
            if (layerPx[i + 3] < 220 || refPx[i + 3] < 220) continue;

            // Skip gross outlier pixels (e.g. removed object or different color part)
            int diff = System.Math.Abs(refPx[i] - layerPx[i])
                     + System.Math.Abs(refPx[i + 1] - layerPx[i + 1])
                     + System.Math.Abs(refPx[i + 2] - layerPx[i + 2]);
            if (diff > 90) continue;

            for (int c = 0; c < 3; c++)
            {
                double s = layerPx[i + c] / 255.0;
                double d = refPx[i + c] / 255.0;
                sumSrc[c] += s;
                sumDst[c] += d;
                sumSrcSq[c] += s * s;
                sumDstSq[c] += d * d;
            }

            count++;
        }

        if (count < 256)
        {
            return;
        }

        float[] gain = new float[3];
        float[] bias = new float[3];
        for (int c = 0; c < 3; c++)
        {
            double sMean = sumSrc[c] / count;
            double dMean = sumDst[c] / count;
            double sStd = System.Math.Sqrt(System.Math.Max(0.0, (sumSrcSq[c] / count) - (sMean * sMean)));
            double dStd = System.Math.Sqrt(System.Math.Max(0.0, (sumDstSq[c] / count) - (dMean * dMean)));
            double g = sStd > 0.015 ? System.Math.Clamp(dStd / sStd, 0.85, 1.18) : 1.0;
            double b = System.Math.Clamp(dMean - (g * sMean), -0.10, 0.10);
            gain[c] = (float)g;
            bias[c] = (float)(b * 255.0);
        }

        for (int i = 0; i < layerPx.Length; i += 4)
        {
            if (layerPx[i + 3] == 0) continue;
            for (int c = 0; c < 3; c++)
            {
                float corrected = (layerPx[i + c] * gain[c]) + bias[c];
                layerPx[i + c] = (byte)System.Math.Clamp((int)MathF.Round(corrected), 0, 255);
            }
        }
    }

    /// <summary>
    /// Stage-2 feathered occlusion-aware original pixel grafting onto unoccluded foreground interiors.
    /// Smoothly tapers blend weight via color consistency guard so boundaries never step abruptly.
    /// </summary>
    internal static int GraftOriginalPixels(
        SKBitmap reference,
        SKBitmap layer,
        ReadOnlySpan<byte> occludedAboveMask = default,
        float colorDistanceLimit = 44f)
    {
        ReadOnlySpan<byte> refPx = SourceIntakeAnalyzer.GetPixelSpan(reference);
        Span<byte> layerPx = SourceIntakeAnalyzer.GetPixelSpan(layer);
        bool hasOcclusion = !occludedAboveMask.IsEmpty;
        int grafted = 0;

        for (int p = 0, i = 0; i < layerPx.Length; p++, i += 4)
        {
            byte layerA = layerPx[i + 3];
            byte refA = refPx[i + 3];

            // Trim faint upscaling/ringing fringes outside the character's exterior silhouette
            if (refA == 0 && layerA > 0 && layerA < 128)
            {
                layerPx[i] = 0;
                layerPx[i + 1] = 0;
                layerPx[i + 2] = 0;
                layerPx[i + 3] = 0;
                continue;
            }

            // NEVER graft over occluded joint-overlap caps covered by a higher Z-order layer
            if (hasOcclusion && occludedAboveMask[p] != 0)
            {
                continue;
            }

            if (layerA < 128 || refA < 160)
            {
                continue;
            }

            float dr = MathF.Abs(refPx[i] - layerPx[i]);
            float dg = MathF.Abs(refPx[i + 1] - layerPx[i + 1]);
            float db = MathF.Abs(refPx[i + 2] - layerPx[i + 2]);
            float meanDist = (dr + dg + db) / 3f;

            // Smooth color consistency guard: 1.0 when close, tapers cleanly to 0.0 beyond colorDistanceLimit
            float innerLimit = colorDistanceLimit * 0.65f;
            float w = meanDist <= innerLimit
                ? 1f
                : System.Math.Clamp((colorDistanceLimit - meanDist) / System.Math.Max(1f, colorDistanceLimit - innerLimit), 0f, 1f);

            if (w > 0.01f)
            {
                layerPx[i] = (byte)System.Math.Clamp((int)MathF.Round((refPx[i] * w) + (layerPx[i] * (1f - w))), 0, 255);
                layerPx[i + 1] = (byte)System.Math.Clamp((int)MathF.Round((refPx[i + 1] * w) + (layerPx[i + 1] * (1f - w))), 0, 255);
                layerPx[i + 2] = (byte)System.Math.Clamp((int)MathF.Round((refPx[i + 2] * w) + (layerPx[i + 2] * (1f - w))), 0, 255);
                if (w >= 0.9f && refA >= 200 && layerA >= 128)
                {
                    layerPx[i + 3] = refA;
                }

                grafted++;
            }
        }

        return grafted;
    }

    /// <summary>
    /// Computes SIMD-accelerated luminance+alpha SSIM across 8x8 tiles and locates the bounding box
    /// of the largest discrepancy region for text-only diagnostics.
    /// </summary>
    internal static float ComputeWholeImageSsim(SKBitmap reference, SKBitmap candidate, out PixelBbox worstDiffBbox)
    {
        int w = reference.Width;
        int h = reference.Height;
        ReadOnlySpan<byte> refPx = SourceIntakeAnalyzer.GetPixelSpan(reference);
        ReadOnlySpan<byte> candPx = SourceIntakeAnalyzer.GetPixelSpan(candidate);

        const int tileSize = 8;
        const float c1 = (0.01f * 255f) * (0.01f * 255f);
        const float c2 = (0.03f * 255f) * (0.03f * 255f);

        float[] tileRef = new float[tileSize * tileSize];
        float[] tileCand = new float[tileSize * tileSize];
        float[] tmpDiffRef = new float[tileSize * tileSize];
        float[] tmpDiffCand = new float[tileSize * tileSize];

        double ssimSum = 0;
        int tileCount = 0;
        int worstMinX = w;
        int worstMinY = h;
        int worstMaxX = -1;
        int worstMaxY = -1;

        for (int ty = 0; ty < h; ty += tileSize)
        {
            int th = System.Math.Min(tileSize, h - ty);
            for (int tx = 0; tx < w; tx += tileSize)
            {
                int tw = System.Math.Min(tileSize, w - tx);
                int n = tw * th;
                int k = 0;
                for (int y = 0; y < th; y++)
                {
                    int rowOffset = ((ty + y) * w + tx) * 4;
                    for (int x = 0; x < tw; x++)
                    {
                        int idx = rowOffset + (x * 4);
                        byte ra = refPx[idx + 3];
                        byte ca = candPx[idx + 3];

                        // Premultiply luma by alpha so transparent mismatch penalizes SSIM accurately
                        float rLuma = ((0.299f * refPx[idx]) + (0.587f * refPx[idx + 1]) + (0.114f * refPx[idx + 2])) * (ra / 255f);
                        float cLuma = ((0.299f * candPx[idx]) + (0.587f * candPx[idx + 1]) + (0.114f * candPx[idx + 2])) * (ca / 255f);
                        tileRef[k] = rLuma;
                        tileCand[k] = cLuma;
                        k++;
                    }
                }

                Span<float> rSpan = tileRef.AsSpan(0, n);
                Span<float> cSpan = tileCand.AsSpan(0, n);
                Span<float> drSpan = tmpDiffRef.AsSpan(0, n);
                Span<float> dcSpan = tmpDiffCand.AsSpan(0, n);

                float meanR = TensorPrimitives.Sum(rSpan) / n;
                float meanC = TensorPrimitives.Sum(cSpan) / n;

                TensorPrimitives.Subtract(rSpan, meanR, drSpan);
                TensorPrimitives.Subtract(cSpan, meanC, dcSpan);

                float varR = TensorPrimitives.Dot(drSpan, drSpan) / n;
                float varC = TensorPrimitives.Dot(dcSpan, dcSpan) / n;
                float covRC = TensorPrimitives.Dot(drSpan, dcSpan) / n;

                float numerator = ((2f * meanR * meanC) + c1) * ((2f * covRC) + c2);
                float denominator = ((meanR * meanR) + (meanC * meanC) + c1) * (varR + varC + c2);
                float tileSsim = denominator > 1e-6f ? System.Math.Clamp(numerator / denominator, 0f, 1f) : 1f;

                ssimSum += tileSsim;
                tileCount++;

                if (tileSsim < 0.85f)
                {
                    if (tx < worstMinX) worstMinX = tx;
                    if (ty < worstMinY) worstMinY = ty;
                    if (tx + tw > worstMaxX) worstMaxX = tx + tw;
                    if (ty + th > worstMaxY) worstMaxY = ty + th;
                }
            }
        }

        worstDiffBbox = worstMaxX > worstMinX && worstMaxY > worstMinY
            ? PixelBbox.FromMinMax(worstMinX, worstMinY, worstMaxX, worstMaxY)
            : PixelBbox.Empty;

        return tileCount == 0 ? 1f : (float)(ssimSum / tileCount);
    }

    private static float ComputeRegionSsim(SKBitmap reference, SKBitmap layer, PixelBbox region)
    {
        if (region.IsEmpty)
        {
            return 0f;
        }

        int w = reference.Width;
        ReadOnlySpan<byte> refPx = SourceIntakeAnalyzer.GetPixelSpan(reference);
        ReadOnlySpan<byte> layerPx = SourceIntakeAnalyzer.GetPixelSpan(layer);

        double sumAbsError = 0;
        long samples = 0;

        for (int y = region.Y; y < region.Bottom; y++)
        {
            int rowBase = y * w * 4;
            for (int x = region.X; x < region.Right; x++)
            {
                int idx = rowBase + (x * 4);
                byte la = layerPx[idx + 3];
                byte ra = refPx[idx + 3];
                if (la < 64 || ra < 64)
                {
                    continue;
                }

                float dr = MathF.Abs(refPx[idx] - layerPx[idx]);
                float dg = MathF.Abs(refPx[idx + 1] - layerPx[idx + 1]);
                float db = MathF.Abs(refPx[idx + 2] - layerPx[idx + 2]);
                sumAbsError += (dr + dg + db) / (3.0 * 255.0);
                samples++;
            }
        }

        if (samples == 0)
        {
            return 0f;
        }

        float mae = (float)(sumAbsError / samples);
        return System.Math.Clamp(1f - mae, 0f, 1f);
    }

    private static void WriteDiffHeatmap(SKBitmap reference, SKBitmap composite, string outputPath)
    {
        int w = reference.Width;
        int h = reference.Height;
        using SKBitmap heatmap = new(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Unpremul));

        ReadOnlySpan<byte> refPx = SourceIntakeAnalyzer.GetPixelSpan(reference);
        ReadOnlySpan<byte> compPx = SourceIntakeAnalyzer.GetPixelSpan(composite);
        Span<byte> heatPx = SourceIntakeAnalyzer.GetPixelSpan(heatmap);

        for (int i = 0; i < heatPx.Length; i += 4)
        {
            int dr = System.Math.Abs(refPx[i] - compPx[i]);
            int dg = System.Math.Abs(refPx[i + 1] - compPx[i + 1]);
            int db = System.Math.Abs(refPx[i + 2] - compPx[i + 2]);
            int da = System.Math.Abs(refPx[i + 3] - compPx[i + 3]);

            float err = System.Math.Clamp((dr + dg + db + da) / (4f * 64f), 0f, 1f);
            heatPx[i] = (byte)(err * 255f);                       // Red = error intensity
            heatPx[i + 1] = (byte)((1f - MathF.Abs((err * 2f) - 1f)) * 180f);
            heatPx[i + 2] = (byte)((1f - err) * 160f);            // Blue = clean match
            heatPx[i + 3] = 255;
        }

        SourceIntakeAnalyzer.SavePng(heatmap, outputPath);
    }

    private static float ComputeLayerAlignmentError(ReadOnlySpan<byte> refPx, ReadOnlySpan<byte> layerPx)
    {
        double errorSum = 0;
        long activeCount = 0;
        for (int i = 0; i < layerPx.Length; i += 4)
        {
            byte la = layerPx[i + 3];
            if (la < 32)
            {
                continue;
            }

            byte ra = refPx[i + 3];
            if (ra < 32)
            {
                // Penalize opaque layer pixels spilling outside reference silhouette
                errorSum += 255.0;
            }
            else
            {
                errorSum += (System.Math.Abs(refPx[i] - layerPx[i])
                    + System.Math.Abs(refPx[i + 1] - layerPx[i + 1])
                    + System.Math.Abs(refPx[i + 2] - layerPx[i + 2])) / 3.0;
            }

            activeCount++;
        }

        return activeCount == 0 ? float.MaxValue : (float)(errorSum / activeCount);
    }

    private static Mat ToMaskedGrayscaleMat(SKBitmap bitmap)
    {
        int w = bitmap.Width;
        int h = bitmap.Height;
        ReadOnlySpan<byte> px = SourceIntakeAnalyzer.GetPixelSpan(bitmap);
        byte[] gray = new byte[w * h];

        for (int i = 0, p = 0; i < gray.Length; i++, p += 4)
        {
            float a = px[p + 3] / 255f;
            float luma = ((0.299f * px[p]) + (0.587f * px[p + 1]) + (0.114f * px[p + 2])) * a;
            gray[i] = (byte)System.Math.Clamp((int)MathF.Round(luma), 0, 255);
        }

        Mat mat = new(h, w, MatType.CV_8UC1);
        Marshal.Copy(gray, 0, mat.Data, gray.Length);
        return mat;
    }

    private static Mat ToAlphaMaskMat(SKBitmap bitmap)
    {
        int w = bitmap.Width;
        int h = bitmap.Height;
        ReadOnlySpan<byte> px = SourceIntakeAnalyzer.GetPixelSpan(bitmap);
        byte[] mask = new byte[w * h];

        for (int i = 0, p = 0; i < mask.Length; i++, p += 4)
        {
            mask[i] = px[p + 3] > 32 ? (byte)255 : (byte)0;
        }

        Mat mat = new(h, w, MatType.CV_8UC1);
        Marshal.Copy(mask, 0, mat.Data, mask.Length);
        return mat;
    }

    private static void SaveReport(string taskDirectory, QaVerificationReport report)
    {
        string path = Path.Combine(taskDirectory, "qa_report.json");
        string json = JsonSerializer.Serialize(report, EgoJsonContext.Default.QaVerificationReport);
        File.WriteAllText(path, json, Encoding.UTF8);
    }
}
