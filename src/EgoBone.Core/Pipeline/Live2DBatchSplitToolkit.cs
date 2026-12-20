using System.Text;
using System.Text.Json;
using EgoBone.Core.Intake;
using EgoBone.Core.Math;
using EgoBone.Core.Models;
using OpenCvSharp;
using SkiaSharp;

namespace EgoBone.Core.Pipeline;

public sealed record CropWindowSpec(
    string PassName,
    PixelBbox CropBoxPx,
    int TargetResolutionPx,
    string CroppedImagePath);

public sealed record FeatureRegistrationResult(
    bool Applied,
    int InlierCount,
    float EstimatedScale,
    float ShiftX,
    float ShiftY,
    string Notes);

public sealed record RearHairAuditResult(
    bool Passed,
    int FaceCorePixels,
    int MissingRearPixelsBefore,
    int MissingRearPixelsAfter,
    float CoveragePercent,
    bool UsedUnderlayInsert,
    string Guidance);

public sealed record ExpressionKitAssemblyResult(
    bool Success,
    PixelBbox HeadCropBox,
    List<string> WrittenLayers,
    string Guidance);

public sealed record OutfitSwapAssemblyResult(
    bool Success,
    string SkinId,
    string SkinName,
    string OutfitLayersDir,
    string OutputEskinPath,
    List<string> WrittenLayers,
    int ArmSplitX,
    string Guidance);

/// <summary>
/// Clean-room deterministic C# 14 toolkit supporting the 4-pass progressive-crop Live2D
/// decomposition pipeline (P1 full-body -> P2 face crop || P3 hair crop -> P4 tight eye crop):
/// - Head/eye crop box computation with long-hair height capping (1.25x width)
/// - Fake painted checkerboard detection and native RGBA enforcement
/// - SIFT/ORB similarity registration (recovering 2x-3x zoom & translation drift)
/// - Emptiest-column left/right eye & brow splitting (_R viewer-left, _L viewer-right)
/// - Long side-hair continuation below the head crop from P1 whole-head layer
/// - Offline rear-hair behind-face coverage audit & shadowed underlay repair
/// </summary>
public static class Live2DBatchSplitToolkit
{
    /// <summary>
    /// Computes the square head crop box from P1's registered whole-head layer.
    /// Caps vertical height at 1.25 * headWidth so waist-length side locks do not shrink the face.
    /// </summary>
    public static PixelBbox ComputeCappedHeadCropBox(PixelBbox wholeHeadBounds, CanvasSize canvas, float marginRatio = 0.14f)
    {
        if (wholeHeadBounds.IsEmpty)
        {
            int fallbackSide = System.Math.Min(canvas.Width, canvas.Height / 2);
            return new PixelBbox((canvas.Width - fallbackSide) / 2, 0, fallbackSide, fallbackSide);
        }

        int cappedHeight = System.Math.Min(wholeHeadBounds.Height, (int)MathF.Round(wholeHeadBounds.Width * 1.25f));
        int baseSide = System.Math.Max(wholeHeadBounds.Width, cappedHeight);
        int side = System.Math.Min(System.Math.Min(canvas.Width, canvas.Height), (int)MathF.Ceiling(baseSide * (1f + (2f * marginRatio))));

        int centerX = (int)MathF.Round(wholeHeadBounds.Center.X);
        int centerY = wholeHeadBounds.Y + (cappedHeight / 2);

        int x = System.Math.Clamp(centerX - (side / 2), 0, System.Math.Max(0, canvas.Width - side));
        int y = System.Math.Clamp(centerY - (side / 2), 0, System.Math.Max(0, canvas.Height - side));
        return new PixelBbox(x, y, side, side);
    }

    /// <summary>
    /// Computes a tight square crop box around P2's paired eye layer (side = 1.4 * eyePairWidth)
    /// so each eye stays >= 400 px wide when upscaled to 1536x1536 for sclera/iris/lash separation.
    /// </summary>
    public static PixelBbox ComputeEyeCropBox(PixelBbox eyePairBounds, CanvasSize canvas, float widthMultiplier = 1.4f)
    {
        if (eyePairBounds.IsEmpty)
        {
            return PixelBbox.Empty;
        }

        int side = System.Math.Clamp(
            (int)MathF.Ceiling(System.Math.Max(eyePairBounds.Width * widthMultiplier, eyePairBounds.Height * 2.2f)),
            64,
            System.Math.Min(canvas.Width, canvas.Height));

        int cx = (int)MathF.Round(eyePairBounds.Center.X);
        int cy = (int)MathF.Round(eyePairBounds.Center.Y);
        int x = System.Math.Clamp(cx - (side / 2), 0, System.Math.Max(0, canvas.Width - side));
        int y = System.Math.Clamp(cy - (side / 2), 0, System.Math.Max(0, canvas.Height - side));
        return new PixelBbox(x, y, side, side);
    }

    /// <summary>
    /// Crops a square region from the source image and upscales it to targetResolutionPx (default 1536)
    /// using Mitchell resampling in premultiplied space so P2/P3/P4 passes receive crisp facial detail.
    /// </summary>
    public static CropWindowSpec ExportUpscaledCrop(
        string sourceImagePath,
        PixelBbox cropBox,
        string outputCropPath,
        string passName,
        int targetResolutionPx = 1536)
    {
        using SKBitmap src = SourceIntakeAnalyzer.DecodeAsRgba8888(sourceImagePath);
        using SKBitmap cropped = new(new SKImageInfo(cropBox.Width, cropBox.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        ReadOnlySpan<byte> srcPx = SourceIntakeAnalyzer.GetPixelSpan(src);
        Span<byte> dstPx = SourceIntakeAnalyzer.GetPixelSpan(cropped);

        int rowBytes = cropBox.Width * 4;
        for (int y = 0; y < cropBox.Height; y++)
        {
            int srcOff = ((cropBox.Y + y) * src.Width + cropBox.X) * 4;
            srcPx.Slice(srcOff, rowBytes).CopyTo(dstPx.Slice(y * rowBytes, rowBytes));
        }

        using SKBitmap upscaled = LayerQaVerifier.ResampleMitchell(cropped, targetResolutionPx, targetResolutionPx);
        SourceIntakeAnalyzer.SavePng(upscaled, outputCropPath);
        return new CropWindowSpec(passName, cropBox, targetResolutionPx, Path.GetFullPath(outputCropPath));
    }

    /// <summary>
    /// Pastes a crop-space transparent layer back onto a full-canvas transparent RGBA image at cropBox.
    /// </summary>
    public static SKBitmap PasteCropBackToFullCanvas(SKBitmap cropLayer, PixelBbox cropBox, CanvasSize fullCanvas)
    {
        using SKBitmap resized = (cropLayer.Width == cropBox.Width && cropLayer.Height == cropBox.Height)
            ? cropLayer.Copy()
            : LayerQaVerifier.ResampleMitchell(cropLayer, cropBox.Width, cropBox.Height);

        SKBitmap full = new(new SKImageInfo(fullCanvas.Width, fullCanvas.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        Span<byte> dst = SourceIntakeAnalyzer.GetPixelSpan(full);
        dst.Clear();

        ReadOnlySpan<byte> src = SourceIntakeAnalyzer.GetPixelSpan(resized);
        int rowBytes = cropBox.Width * 4;
        for (int y = 0; y < cropBox.Height; y++)
        {
            int dy = cropBox.Y + y;
            if ((uint)dy >= (uint)fullCanvas.Height) continue;
            int dstOff = (dy * fullCanvas.Width + cropBox.X) * 4;
            src.Slice(y * rowBytes, rowBytes).CopyTo(dst.Slice(dstOff, rowBytes));
        }

        return full;
    }

    /// <summary>
    /// Detects fake painted grey/white transparency checkerboards on opaque images so downstream
    /// rigging never ingests pseudo-transparent layers.
    /// </summary>
    public static bool DetectFakeCheckerboard(SKBitmap bitmap)
    {
        int w = bitmap.Width;
        int h = bitmap.Height;
        if (w < 32 || h < 32)
        {
            return false;
        }

        ReadOnlySpan<byte> px = SourceIntakeAnalyzer.GetPixelSpan(bitmap);

        // Native transparent image has transparent exterior pixels -> not a painted opaque checkerboard
        int transparentBorder = 0;
        int borderTotal = 0;
        for (int x = 0; x < w; x += 2)
        {
            if (px[(x * 4) + 3] <= 16) transparentBorder++;
            if (px[(((h - 1) * w + x) * 4) + 3] <= 16) transparentBorder++;
            borderTotal += 2;
        }

        if (borderTotal > 0 && transparentBorder / (float)borderTotal > 0.15f)
        {
            return false;
        }

        // Inspect top-left & top-right corner patches for neutral-grey alternating bimodal luma squares
        int patchW = System.Math.Min(64, w / 4);
        int patchH = System.Math.Min(64, h / 4);
        int neutralCount = 0;
        int highBand = 0;
        int lowBand = 0;
        int transitions = 0;
        int total = 0;

        for (int y = 0; y < patchH; y++)
        {
            int prevBand = -1;
            for (int x = 0; x < patchW; x++)
            {
                int idx = ((y * w) + x) * 4;
                byte r = px[idx];
                byte g = px[idx + 1];
                byte b = px[idx + 2];
                int maxC = System.Math.Max(r, System.Math.Max(g, b));
                int minC = System.Math.Min(r, System.Math.Min(g, b));
                total++;

                if (maxC - minC <= 12)
                {
                    neutralCount++;
                    int luma = (r + g + b) / 3;
                    int band = luma >= 232 ? 1 : (luma is >= 170 and <= 222 ? 0 : -1);
                    if (band == 1) highBand++;
                    else if (band == 0) lowBand++;
                    if (band >= 0 && prevBand >= 0 && band != prevBand)
                    {
                        transitions++;
                    }

                    if (band >= 0) prevBand = band;
                }
            }
        }

        if (total == 0)
        {
            return false;
        }

        float neutralRatio = neutralCount / (float)total;
        float highRatio = highBand / (float)total;
        float lowRatio = lowBand / (float)total;
        float transitionDensity = transitions / (float)System.Math.Max(1, patchH);

        return neutralRatio > 0.85f && highRatio > 0.25f && lowRatio > 0.25f && transitionDensity >= 2.0f;
    }

    /// <summary>
    /// Feature-based similarity registration (SIFT with ORB fallback + Lowe ratio 0.75 + RANSAC
    /// EstimateAffinePartial2D) snapping zoomed or shifted generated layers back to exact reference pixels.
    /// </summary>
    public static FeatureRegistrationResult RegisterLayerToReference(SKBitmap reference, SKBitmap candidateLayer)
    {
        try
        {
            int w = reference.Width;
            int h = reference.Height;

            using SKBitmap sized = (candidateLayer.Width == w && candidateLayer.Height == h)
                ? candidateLayer.Copy()
                : LayerQaVerifier.ResampleMitchell(candidateLayer, w, h);

            using Mat refGray = ToGrayscaleMat(reference, alphaMaskOnly: false);
            using Mat candGray = ToGrayscaleMat(sized, alphaMaskOnly: false);
            using Mat candMask = ToAlphaMaskMat(sized);

            if (Cv2.CountNonZero(candMask) < 100)
            {
                return new FeatureRegistrationResult(false, 0, 1f, 0f, 0f, "Candidate layer too small for feature registration.");
            }

            using Feature2D detector = TryCreateSiftOrOrb(out NormTypes normType);
            using Mat refDesc = new();
            using Mat candDesc = new();
            detector.DetectAndCompute(refGray, null, out KeyPoint[] refKps, refDesc);
            detector.DetectAndCompute(candGray, candMask, out KeyPoint[] candKps, candDesc);

            if (refKps.Length < 12 || candKps.Length < 12 || refDesc.Empty() || candDesc.Empty())
            {
                return new FeatureRegistrationResult(false, 0, 1f, 0f, 0f, "Insufficient keypoints for feature registration.");
            }

            using BFMatcher matcher = new(normType, crossCheck: false);
            DMatch[][] knn = matcher.KnnMatch(candDesc, refDesc, k: 2);

            List<Point2f> srcPts = [];
            List<Point2f> dstPts = [];
            foreach (DMatch[] pair in knn)
            {
                if (pair.Length == 2 && pair[0].Distance < 0.75f * pair[1].Distance)
                {
                    srcPts.Add(candKps[pair[0].QueryIdx].Pt);
                    dstPts.Add(refKps[pair[0].TrainIdx].Pt);
                }
            }

            if (srcPts.Count < 10)
            {
                return new FeatureRegistrationResult(false, srcPts.Count, 1f, 0f, 0f, "Too few Lowe-ratio matches.");
            }

            using Mat inliers = new();
            using Mat? affine = Cv2.EstimateAffinePartial2D(
                InputArray.Create(srcPts),
                InputArray.Create(dstPts),
                inliers,
                RobustEstimationAlgorithms.RANSAC,
                ransacReprojThreshold: 3.0);

            if (affine is null || affine.Empty())
            {
                return new FeatureRegistrationResult(false, 0, 1f, 0f, 0f, "RANSAC similarity fit did not converge.");
            }

            int inlierCount = Cv2.CountNonZero(inliers);
            double a00 = affine.At<double>(0, 0);
            double a01 = affine.At<double>(0, 1);
            double a10 = affine.At<double>(1, 0);
            double tx = affine.At<double>(0, 2);
            double ty = affine.At<double>(1, 2);
            float scale = (float)System.Math.Sqrt((a00 * a00) + (a10 * a10));

            if (inlierCount < 10 || scale < 0.25f || scale > 4.0f)
            {
                return new FeatureRegistrationResult(false, inlierCount, scale, (float)tx, (float)ty, "Rejected similarity fit outside safe bounds.");
            }

            // Leave untouched if already within 0.6% scale and 2px translation
            float shiftNorm = MathF.Sqrt((float)((tx * tx) + (ty * ty)));
            if (MathF.Abs(scale - 1f) < 0.006f && shiftNorm < 2.0f)
            {
                return new FeatureRegistrationResult(false, inlierCount, scale, (float)tx, (float)ty, "Already aligned within tolerance.");
            }

            Span<byte> candPx = SourceIntakeAnalyzer.GetPixelSpan(sized);
            byte[] srcBytes = candPx.ToArray();
            using Mat srcMat = Mat.FromPixelData(h, w, MatType.CV_8UC4, srcBytes);
            using Mat dstMat = new(h, w, MatType.CV_8UC4);

            Cv2.WarpAffine(
                srcMat,
                dstMat,
                affine,
                new Size(w, h),
                InterpolationFlags.Cubic,
                BorderTypes.Constant,
                Scalar.All(0));

            byte[] warpedBytes = new byte[srcBytes.Length];
            System.Runtime.InteropServices.Marshal.Copy(dstMat.Data, warpedBytes, 0, warpedBytes.Length);

            if (candidateLayer.Width == w && candidateLayer.Height == h)
            {
                warpedBytes.CopyTo(SourceIntakeAnalyzer.GetPixelSpan(candidateLayer));
            }
            else
            {
                using SKBitmap warpedRefSize = new(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Unpremul));
                warpedBytes.CopyTo(SourceIntakeAnalyzer.GetPixelSpan(warpedRefSize));
                using SKBitmap resampledBack = LayerQaVerifier.ResampleMitchell(warpedRefSize, candidateLayer.Width, candidateLayer.Height);
                SourceIntakeAnalyzer.GetPixelSpan(resampledBack).CopyTo(SourceIntakeAnalyzer.GetPixelSpan(candidateLayer));
            }

            return new FeatureRegistrationResult(true, inlierCount, scale, (float)tx, (float)ty, $"Registered via feature similarity (scale={scale:F3}, shift=({tx:F1},{ty:F1}), inliers={inlierCount}).");
        }
        catch (Exception ex)
        {
            return new FeatureRegistrationResult(false, 0, 1f, 0f, 0f, $"Feature registration skipped: {ex.Message}");
        }
    }

    /// <summary>
    /// Splits a paired symmetric layer (eyes, sclera, iris, highlights, lashes, brows) at the emptiest
    /// vertical column near its horizontal center into viewer-left (_R) and viewer-right (_L) full-canvas layers.
    /// </summary>
    public static (SKBitmap CharacterRightViewerLeft, SKBitmap CharacterLeftViewerRight, int SplitX)
        SplitLeftRightAtEmptiestColumn(SKBitmap pairedLayer, int? overrideSplitX = null)
    {
        int w = pairedLayer.Width;
        int h = pairedLayer.Height;
        ReadOnlySpan<byte> src = SourceIntakeAnalyzer.GetPixelSpan(pairedLayer);

        int splitX = overrideSplitX ?? FindEmptiestCenterColumn(src, w, h);

        SKBitmap viewerLeft = new(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        SKBitmap viewerRight = new(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        Span<byte> leftPx = SourceIntakeAnalyzer.GetPixelSpan(viewerLeft);
        Span<byte> rightPx = SourceIntakeAnalyzer.GetPixelSpan(viewerRight);
        leftPx.Clear();
        rightPx.Clear();

        for (int y = 0; y < h; y++)
        {
            int rowBase = y * w * 4;
            int leftBytes = splitX * 4;
            int rightBytes = (w - splitX) * 4;
            if (leftBytes > 0)
            {
                src.Slice(rowBase, leftBytes).CopyTo(leftPx.Slice(rowBase, leftBytes));
            }

            if (rightBytes > 0)
            {
                src.Slice(rowBase + leftBytes, rightBytes).CopyTo(rightPx.Slice(rowBase + leftBytes, rightBytes));
            }
        }

        return (viewerLeft, viewerRight, splitX);
    }

    /// <summary>
    /// Extends chest-length side hair/braids cut off at the bottom of the P2/P3 head crop by splicing
    /// the below-crop exterior portion of P1's whole-head layer (with 3% vertical overlap) underneath
    /// hair_side_R (viewer-left) and hair_side_L (viewer-right).
    /// </summary>
    public static void ContinueLongSideHairBelowHeadCrop(
        SKBitmap p1WholeHead,
        SKBitmap hairSideRViewerLeft,
        SKBitmap hairSideLViewerRight,
        PixelBbox headCropBox)
    {
        int w = p1WholeHead.Width;
        int h = p1WholeHead.Height;
        int overlapPx = System.Math.Max(4, (int)MathF.Round(headCropBox.Height * 0.03f));
        int startY = System.Math.Max(0, headCropBox.Bottom - overlapPx);
        int centerX = headCropBox.X + (headCropBox.Width / 2);

        ReadOnlySpan<byte> headPx = SourceIntakeAnalyzer.GetPixelSpan(p1WholeHead);
        Span<byte> sideR = SourceIntakeAnalyzer.GetPixelSpan(hairSideRViewerLeft);
        Span<byte> sideL = SourceIntakeAnalyzer.GetPixelSpan(hairSideLViewerRight);

        for (int y = startY; y < h; y++)
        {
            int rowBase = y * w * 4;
            for (int x = 0; x < w; x++)
            {
                int idx = rowBase + (x * 4);
                byte ha = headPx[idx + 3];
                if (ha <= 12) continue;

                Span<byte> target = x < centerX ? sideR : sideL;
                // Composite head continuation UNDER existing side hair (destination-over)
                byte ta = target[idx + 3];
                if (ta < 245)
                {
                    float fgA = ta / 255f;
                    float bgA = ha / 255f;
                    float outA = fgA + (bgA * (1f - fgA));
                    if (outA > 1e-4f)
                    {
                        target[idx] = (byte)System.Math.Clamp((int)MathF.Round(((target[idx] * fgA) + (headPx[idx] * bgA * (1f - fgA))) / outA), 0, 255);
                        target[idx + 1] = (byte)System.Math.Clamp((int)MathF.Round(((target[idx + 1] * fgA) + (headPx[idx + 1] * bgA * (1f - fgA))) / outA), 0, 255);
                        target[idx + 2] = (byte)System.Math.Clamp((int)MathF.Round(((target[idx + 2] * fgA) + (headPx[idx + 2] * bgA * (1f - fgA))) / outA), 0, 255);
                        target[idx + 3] = (byte)System.Math.Clamp((int)MathF.Round(outA * 255f), 0, 255);
                    }
                }
            }
        }
    }

    /// <summary>
    /// Offline rear-hair coverage audit: erodes face_base by 5% to ignore anti-aliased outlines and verifies
    /// continuous opaque rear hair (alpha >= 128) behind the face interior. When an optional P3 shadowed
    /// underlay insert is provided, fills missing behind-face holes seamlessly without overwriting visible hair.
    /// </summary>
    public static RearHairAuditResult AuditAndRepairRearHairCoverage(
        SKBitmap backHair,
        SKBitmap faceBase,
        SKBitmap? shadowedUnderlayInsert = null)
    {
        int w = faceBase.Width;
        int h = faceBase.Height;
        PixelBbox faceBounds = SourceIntakeAnalyzer.ComputeSilhouetteMetrics(faceBase, out _, out _);
        if (faceBounds.IsEmpty)
        {
            return new RearHairAuditResult(true, 0, 0, 0, 100f, false, "Face base empty; skipped rear-hair coverage audit.");
        }

        int erodeRadius = System.Math.Max(2, (int)MathF.Round(System.Math.Min(faceBounds.Width, faceBounds.Height) * 0.05f));
        using Mat faceMask = ToAlphaMaskMat(faceBase);
        using Mat kernel = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size((erodeRadius * 2) + 1, (erodeRadius * 2) + 1));
        using Mat erodedFace = new();
        Cv2.Erode(faceMask, erodedFace, kernel);

        byte[] erodedBytes = new byte[w * h];
        System.Runtime.InteropServices.Marshal.Copy(erodedFace.Data, erodedBytes, 0, erodedBytes.Length);

        Span<byte> backPx = SourceIntakeAnalyzer.GetPixelSpan(backHair);
        int coreCount = 0;
        int missingBefore = 0;

        for (int p = 0; p < erodedBytes.Length; p++)
        {
            if (erodedBytes[p] == 0) continue;
            coreCount++;
            if (backPx[(p * 4) + 3] < 128)
            {
                missingBefore++;
            }
        }

        bool usedInsert = false;
        int missingAfter = missingBefore;

        if (missingBefore > 0 && shadowedUnderlayInsert is not null &&
            shadowedUnderlayInsert.Width == w && shadowedUnderlayInsert.Height == h)
        {
            ReadOnlySpan<byte> insPx = SourceIntakeAnalyzer.GetPixelSpan(shadowedUnderlayInsert);
            // Expand repair region slightly around face bounds so head-turn margin is covered
            int marginX = (int)MathF.Round(faceBounds.Width * 0.12f);
            int marginY = (int)MathF.Round(faceBounds.Height * 0.12f);
            int rx0 = System.Math.Max(0, faceBounds.X - marginX);
            int ry0 = System.Math.Max(0, faceBounds.Y - marginY);
            int rx1 = System.Math.Min(w, faceBounds.Right + marginX);
            int ry1 = System.Math.Min(h, faceBounds.Bottom + marginY);

            for (int y = ry0; y < ry1; y++)
            {
                int rowBase = y * w;
                for (int x = rx0; x < rx1; x++)
                {
                    int idx = (rowBase + x) * 4;
                    byte ia = insPx[idx + 3];
                    if (ia < 16) continue;
                    byte ba = backPx[idx + 3];
                    if (ba < 245)
                    {
                        // Composite underlay insert strictly BEHIND existing back hair
                        float fgA = ba / 255f;
                        float bgA = ia / 255f;
                        float outA = fgA + (bgA * (1f - fgA));
                        if (outA > 1e-4f)
                        {
                            backPx[idx] = (byte)System.Math.Clamp((int)MathF.Round(((backPx[idx] * fgA) + (insPx[idx] * bgA * (1f - fgA))) / outA), 0, 255);
                            backPx[idx + 1] = (byte)System.Math.Clamp((int)MathF.Round(((backPx[idx + 1] * fgA) + (insPx[idx + 1] * bgA * (1f - fgA))) / outA), 0, 255);
                            backPx[idx + 2] = (byte)System.Math.Clamp((int)MathF.Round(((backPx[idx + 2] * fgA) + (insPx[idx + 2] * bgA * (1f - fgA))) / outA), 0, 255);
                            backPx[idx + 3] = (byte)System.Math.Clamp((int)MathF.Round(outA * 255f), 0, 255);
                            usedInsert = true;
                        }
                    }
                }
            }

            missingAfter = 0;
            for (int p = 0; p < erodedBytes.Length; p++)
            {
                if (erodedBytes[p] != 0 && backPx[(p * 4) + 3] < 128)
                {
                    missingAfter++;
                }
            }
        }

        float coveragePct = coreCount == 0 ? 100f : 100f * (coreCount - missingAfter) / coreCount;
        bool passed = missingAfter == 0 || coveragePct >= 99.5f;
        string guidance = passed
            ? $"Rear hair covers {coveragePct:F2}% of face interior ({missingAfter} missing px); safe for head yaw/pitch."
            : $"Rear hair has a behind-face transparency gap ({missingAfter}/{coreCount} px missing, {coveragePct:F2}% coverage). Composite P3 shadowed rear insert or repaint continuous inner nape shadow before rigging.";

        return new RearHairAuditResult(passed, coreCount, missingBefore, missingAfter, coveragePct, usedInsert, guidance);
    }

    /// <summary>
    /// Emits a clean-room 4-pass core + optional Pass 5 (One-Click Expression/Sticker Kit) +
    /// Pass 6 (One-Click Outfit Swap) Live2D batch split plan into workspace/tasks/&lt;taskId&gt;/batch_4pass_plan.json.
    /// </summary>
    public static string Write4PassBatchPlan(
        string taskDirectory,
        CanvasSize canvas,
        bool includeExpressionKit = true,
        string? outfitTheme = null)
    {
        string planPath = Path.Combine(taskDirectory, "batch_4pass_plan.json");
        string rawOutfitTheme = string.IsNullOrWhiteSpace(outfitTheme)
            ? "alternate_outfit"
            : outfitTheme.Trim();
        string encodedOutfitTheme = JsonEncodedText.Encode(rawOutfitTheme).ToString();
        string encodedAssembleCmd = JsonEncodedText.Encode(
            $"egobone assemble-outfit <taskDir> --sheet <p6_grid.png> --skin-id {SanitizeId(rawOutfitTheme)} --skin-name \"{rawOutfitTheme}\"").ToString();

        StringBuilder sb = new();
        sb.AppendLine("{");
        sb.AppendLine("  \"workflow\": \"egobone-live2d-progressive-crop-v2\",");
        sb.AppendLine($"  \"canvas\": {{ \"width\": {canvas.Width}, \"height\": {canvas.Height} }},");
        sb.AppendLine("  \"nativeAlphaRule\": \"Output true 32-bit RGBA PNG with alpha=0 outside each part (or flat #00FF00 chroma green 2x2 grid for slice-grid algebraic despill); never paint a checkerboard.\",");
        sb.AppendLine("  \"passes\": [");
        sb.AppendLine("    { \"pass\": \"P1_body\", \"required\": true, \"grid\": \"2x2\", \"input\": \"00_source_clean.png\", \"layers\": [\"01_whole_head\", \"02_body_torso_clothes\", \"03_arms_and_hands_pair\", \"04_back_hair_and_tail\"] },");
        sb.AppendLine("    { \"pass\": \"P2_face\", \"required\": true, \"grid\": \"2x2\", \"input\": \"crops/p2_head_1536.png (height capped at 1.25x headWidth)\", \"layers\": [\"05_face_base\", \"18_mouth_neutral\", \"18_mouth_open\", \"14_brows_pair\"] },");
        sb.AppendLine("    { \"pass\": \"P3_hair\", \"required\": true, \"grid\": \"2x2\", \"input\": \"crops/p2_head_1536.png (parallel with P2)\", \"layers\": [\"16_hair_side_r\", \"17_hair_side_l\", \"19_hair_bangs\", \"20_headwear_cat_ears\"] },");
        sb.Append("    { \"pass\": \"P4_eyes\", \"required\": true, \"grid\": \"2x2\", \"input\": \"crops/p4_eyes_1536.png (1.4x eyePairWidth, >=400px per eye)\", \"layers\": [\"06_eyes_sclera_pair\", \"07_eyes_iris_pair\", \"10_eyes_lashes_upper_pair\", \"12_eyes_closed_pair\"] }");

        if (includeExpressionKit)
        {
            sb.AppendLine(",");
            sb.Append("    { \"pass\": \"P5_expression_kit\", \"required\": false, \"feature\": \"one_click_stickers_and_expressions\", \"grid\": \"2x2\", \"input\": \"crops/p2_head_1536.png\", \"layers\": [\"21_blush_overlay\", \"22_mouth_alt\", \"23_eye_fx_overlay\", \"24_emote_fx\"], \"assembleCommand\": \"egobone assemble-expressions <taskDir> --sheet <p5_grid.png>\" }");
        }

        sb.AppendLine(",");
        sb.AppendLine($"    {{ \"pass\": \"P6_outfit_swap\", \"required\": false, \"feature\": \"one_click_outfit_swap\", \"theme\": \"{encodedOutfitTheme}\", \"grid\": \"2x2\", \"input\": \"00_source_clean.png\", \"layers\": [\"02_body_torso_clothes\", \"arms_outfit_pair\", \"20_headwear_cat_ears\", \"01_outfit_back_acc\"], \"assembleCommand\": \"{encodedAssembleCmd}\" }}");
        sb.AppendLine("  ],");
        sb.AppendLine("  \"postProcessing\": [\"detectFakeCheckerboard\", \"registerLayerToReference (SIFT/ORB RANSAC)\", \"continueLongSideHairBelowHeadCrop\", \"splitLeftRightAtEmptiestColumn\", \"auditAndRepairRearHairCoverage\", \"assembleExpressionKitFromSheet\", \"assembleOutfitSwapFromSheet (.eskin + embedded skin)\", \"egobone_verify_layers (ToneLock + OcclusionGraft + AlphaBleed)\"]");
        sb.AppendLine("}");
        File.WriteAllText(planPath, sb.ToString(), Encoding.UTF8);
        return planPath;
    }

    /// <summary>
    /// Pass 5 (One-Click Expression &amp; Sticker Kit): slices a 2x2 #00FF00 expression-kit grid aligned to
    /// the P2/P3 head crop into 21_blush_overlay, 22_mouth_alt, 23_eye_fx_overlay, and 24_emote_fx,
    /// applies face-mask containment &amp; feature-centroid snapping, and writes layers into raw_layers/ &amp; verified_layers/.
    /// </summary>
    public static ExpressionKitAssemblyResult AssembleExpressionKitFromSheet(
        string taskDirectory,
        string sheetImagePath,
        PixelBbox? explicitHeadCropBox = null,
        int borderTrimPx = 8)
    {
        string cleanPath = Path.Combine(taskDirectory, "00_source_clean.png");
        if (!File.Exists(cleanPath))
        {
            throw new FileNotFoundException($"00_source_clean.png not found in task directory: {taskDirectory}");
        }

        using SKBitmap clean = SourceIntakeAnalyzer.DecodeAsRgba8888(cleanPath);
        CanvasSize canvas = new(clean.Width, clean.Height);

        string rawDir = Path.Combine(taskDirectory, "raw_layers");
        string verifiedDir = Path.Combine(taskDirectory, "verified_layers");
        Directory.CreateDirectory(rawDir);
        Directory.CreateDirectory(verifiedDir);

        string? facePath = FindTaskLayerFile(verifiedDir, rawDir, "face_base", "face");
        using SKBitmap? faceBase = facePath is not null ? SourceIntakeAnalyzer.DecodeAsRgba8888(facePath) : null;

        PixelBbox headBox = explicitHeadCropBox ?? ResolveHeadCropBox(taskDirectory, canvas, faceBase);

        using SKBitmap sheet = SourceIntakeAnalyzer.DecodeAsRgba8888(sheetImagePath);
        SKBitmap[] cells = SliceGridAndKeyChroma(sheet, cols: 2, rows: 2, borderTrimPx: borderTrimPx);

        string[] outputNames =
        [
            "21_blush_overlay.png",
            "22_mouth_alt.png",
            "23_eye_fx_overlay.png",
            "24_emote_fx.png"
        ];

        List<string> written = [];
        try
        {
            // Compute anchor targets from existing Live2D face/mouth/iris layers for gentle drift correction
            PixelBbox faceBounds = faceBase is not null
                ? SourceIntakeAnalyzer.ComputeSilhouetteMetrics(faceBase, out _, out _)
                : PixelBbox.Empty;
            PixelBbox mouthRef = TryMeasureTaskLayerBounds(verifiedDir, rawDir, "mouth_neutral", "nose_mouth", "mouth");
            PixelBbox eyeRRef = TryMeasureTaskLayerBounds(verifiedDir, rawDir, "eye_r_iris");
            PixelBbox eyeLRef = TryMeasureTaskLayerBounds(verifiedDir, rawDir, "eye_l_iris");
            PixelBbox eyePairRef = eyeRRef.Union(eyeLRef);

            for (int i = 0; i < System.Math.Min(cells.Length, outputNames.Length); i++)
            {
                using SKBitmap full = PasteCropBackToFullCanvas(cells[i], headBox, canvas);
                PixelBbox bounds = SourceIntakeAnalyzer.ComputeSilhouetteMetrics(full, out _, out _);
                if (bounds.IsEmpty)
                {
                    continue;
                }

                SKBitmap finalLayer = full;
                bool ownsFinal = false;

                if (i == 0 && faceBase is not null && !faceBounds.IsEmpty)
                {
                    // Blush overlay: softly clip inside face_base skin silhouette so cheek glow never bleeds onto hair
                    PixelBbox blushTarget = new(
                        faceBounds.X + (int)(faceBounds.Width * 0.12f),
                        faceBounds.Y + (int)(faceBounds.Height * 0.44f),
                        (int)(faceBounds.Width * 0.76f),
                        (int)(faceBounds.Height * 0.30f));
                    if (MathF.Abs(bounds.Center.Y - blushTarget.Center.Y) > faceBounds.Height * 0.25f)
                    {
                        finalLayer = ShiftBitmap(full, (int)MathF.Round(blushTarget.Center.X - bounds.Center.X), (int)MathF.Round(blushTarget.Center.Y - bounds.Center.Y));
                        ownsFinal = true;
                    }

                    MaskLayerToGuideSilhouette(finalLayer, faceBase, dilatePx: 0, featherPx: 5);
                    PurifyRosyBlushAlpha(finalLayer);
                }
                else if (i == 1 && !mouthRef.IsEmpty)
                {
                    // Alternate mouth: snap gently onto neutral mouth centroid if generated with drift
                    float dx = mouthRef.Center.X - bounds.Center.X;
                    float dy = mouthRef.Center.Y - bounds.Center.Y;
                    float driftLimit = !faceBounds.IsEmpty ? faceBounds.Height * 0.14f : 28f;
                    if (MathF.Sqrt((dx * dx) + (dy * dy)) > driftLimit)
                    {
                        finalLayer = ShiftBitmap(full, (int)MathF.Round(dx), (int)MathF.Round(dy));
                        ownsFinal = true;
                    }
                }
                else if (i == 2 && !eyePairRef.IsEmpty)
                {
                    // Eye FX overlay: snap gently onto eye-pair centroid if drifted
                    float dx = eyePairRef.Center.X - bounds.Center.X;
                    float dy = eyePairRef.Center.Y - bounds.Center.Y;
                    if (MathF.Sqrt((dx * dx) + (dy * dy)) > System.Math.Max(18f, eyePairRef.Height * 0.35f))
                    {
                        finalLayer = ShiftBitmap(full, (int)MathF.Round(dx), (int)MathF.Round(dy));
                        ownsFinal = true;
                    }
                }

                try
                {
                    PixelBbox finalBounds = SourceIntakeAnalyzer.ComputeSilhouetteMetrics(finalLayer, out _, out _);
                    if (finalBounds.IsEmpty)
                    {
                        continue;
                    }

                    string rawOut = Path.Combine(rawDir, outputNames[i]);
                    string verOut = Path.Combine(verifiedDir, outputNames[i]);
                    SourceIntakeAnalyzer.SavePng(finalLayer, rawOut);
                    SourceIntakeAnalyzer.SavePng(finalLayer, verOut);
                    written.Add(outputNames[i]);
                }
                finally
                {
                    if (ownsFinal) finalLayer.Dispose();
                }
            }
        }
        finally
        {
            foreach (SKBitmap c in cells) c.Dispose();
        }

        string guidance = written.Count > 0
            ? $"Assembled {written.Count} Pass-5 expression/sticker layers ({string.Join(", ", written)}). Rebuild rig (`egobone rig`) and pack (`egobone pack`) to bind them to 12 one-click expressions & stickers."
            : "No opaque expression layers were extracted from the 2x2 sheet.";

        return new ExpressionKitAssemblyResult(written.Count > 0, headBox, written, guidance);
    }

    /// <summary>
    /// Pass 6 (One-Click Outfit Swap): slices a 2x2 #00FF00 outfit sheet (torso_clothes, arms_pair,
    /// headwear_acc, optional back_acc), aligns each part to the original character's anchors,
    /// splits arms into 03_arm_r.png + 04_arm_l.png, saves into outfits/&lt;skinId&gt;/, and packs an
    /// incremental hot-mountable .eskin (ESKN) container.
    /// </summary>
    public static OutfitSwapAssemblyResult AssembleOutfitSwapFromSheet(
        string taskDirectory,
        string sheetImagePath,
        string skinId,
        string skinName,
        string? outputEskinPath = null,
        string atlasFormat = "webp",
        int borderTrimPx = 8)
    {
        string cleanPath = Path.Combine(taskDirectory, "00_source_clean.png");
        if (!File.Exists(cleanPath))
        {
            throw new FileNotFoundException($"00_source_clean.png not found in task directory: {taskDirectory}");
        }

        string safeSkinId = SanitizeId(skinId);
        string safeSkinName = string.IsNullOrWhiteSpace(skinName) ? safeSkinId : skinName.Trim();
        string verifiedDir = Path.Combine(taskDirectory, "verified_layers");
        string rawDir = Path.Combine(taskDirectory, "raw_layers");
        string outfitDir = Path.Combine(taskDirectory, "outfits", safeSkinId);
        Directory.CreateDirectory(outfitDir);

        string eskinPath = string.IsNullOrWhiteSpace(outputEskinPath)
            ? Path.Combine(taskDirectory, "exports", $"{safeSkinId}.eskin")
            : outputEskinPath;

        using SKBitmap clean = SourceIntakeAnalyzer.DecodeAsRgba8888(cleanPath);
        CanvasSize canvas = new(clean.Width, clean.Height);

        string? torsoFile = FindTaskLayerFile(verifiedDir, rawDir, "body_inner", "body_torso", "body");
        string? armRFile = FindTaskLayerFile(verifiedDir, rawDir, "arm_r");
        string? armLFile = FindTaskLayerFile(verifiedDir, rawDir, "arm_l");
        string? headwearFile = FindTaskLayerFile(verifiedDir, rawDir, "headwear", "cat_ear", "hat");
        string? backFile = FindTaskLayerFile(verifiedDir, rawDir, "back_hair", "hair_back");

        string torsoOutName = torsoFile is not null ? Path.GetFileName(torsoFile) : "02_body_inner.png";
        string armROutName = armRFile is not null ? Path.GetFileName(armRFile) : "03_arm_r.png";
        string armLOutName = armLFile is not null ? Path.GetFileName(armLFile) : "04_arm_l.png";
        string headwearOutName = headwearFile is not null ? Path.GetFileName(headwearFile) : "20_headwear_cat_ears.png";

        PixelBbox refTorso = MeasureBitmapBounds(torsoFile);
        PixelBbox refArmR = MeasureBitmapBounds(armRFile);
        PixelBbox refArmL = MeasureBitmapBounds(armLFile);
        PixelBbox refArms = refArmR.Union(refArmL);
        PixelBbox refHeadwear = MeasureBitmapBounds(headwearFile);

        int armSplitX = (!refArmR.IsEmpty && !refArmL.IsEmpty)
            ? (int)MathF.Round((refArmR.Right + refArmL.X) * 0.5f)
            : (!refTorso.IsEmpty ? (int)MathF.Round(refTorso.Center.X) : canvas.Width / 2);

        using SKBitmap sheet = SourceIntakeAnalyzer.DecodeAsRgba8888(sheetImagePath);
        SKBitmap[] cells = SliceGridAndKeyChroma(sheet, cols: 2, rows: 2, borderTrimPx: borderTrimPx);
        List<string> written = [];

        try
        {
            // Cell 0 -> main body/torso clothes slot (computes the shared uniform outfit transform!)
            float sharedScale = 1f;
            float sharedOffsetX = 0f;
            float sharedOffsetY = 0f;
            bool hasSharedTransform = false;

            if (cells.Length > 0)
            {
                using SKBitmap alignedTorso = AlignOutfitPartToAnchor(
                    cells[0],
                    clean,
                    refTorso,
                    canvas,
                    out sharedScale,
                    out sharedOffsetX,
                    out sharedOffsetY,
                    out hasSharedTransform);
                if (!SourceIntakeAnalyzer.ComputeSilhouetteMetrics(alignedTorso, out _, out _).IsEmpty)
                {
                    SourceIntakeAnalyzer.SavePng(alignedTorso, Path.Combine(outfitDir, torsoOutName));
                    written.Add(torsoOutName);
                }
            }

            // Cell 1 -> arms_outfit_pair: lock onto Cell 0's exact uniform scale & shoulder alignment
            // so changing sleeve silhouettes (e.g. wide bell sleeves -> short maid puff sleeves)
            // NEVER stretches arms or drags shoulders down to the waist!
            if (cells.Length > 1)
            {
                using SKBitmap alignedArms = AlignArmsWithSharedTransform(
                    cells[1],
                    clean,
                    refTorso,
                    refArms,
                    canvas,
                    sharedScale,
                    sharedOffsetX,
                    sharedOffsetY,
                    hasSharedTransform);
                if (!SourceIntakeAnalyzer.ComputeSilhouetteMetrics(alignedArms, out _, out _).IsEmpty)
                {
                    (SKBitmap armR, SKBitmap armL, int actualSplit) = SplitLeftRightAtEmptiestColumn(alignedArms);
                    armSplitX = actualSplit;
                    using (armR)
                    using (armL)
                    {
                        if (!SourceIntakeAnalyzer.ComputeSilhouetteMetrics(armR, out _, out _).IsEmpty)
                        {
                            SourceIntakeAnalyzer.SavePng(armR, Path.Combine(outfitDir, armROutName));
                            written.Add(armROutName);
                        }

                        if (!SourceIntakeAnalyzer.ComputeSilhouetteMetrics(armL, out _, out _).IsEmpty)
                        {
                            SourceIntakeAnalyzer.SavePng(armL, Path.Combine(outfitDir, armLOutName));
                            written.Add(armLOutName);
                        }
                    }
                }
            }

            // Cell 2 -> matching outfit headwear / hairclip / ears slot (anchor by crown width & top edge
            // so hanging maid ribbons never shrink cat ear scale!)
            if (cells.Length > 2)
            {
                using SKBitmap alignedHeadwear = AlignHeadwearToAnchor(cells[2], clean, refHeadwear, canvas);
                if (!SourceIntakeAnalyzer.ComputeSilhouetteMetrics(alignedHeadwear, out _, out _).IsEmpty)
                {
                    SourceIntakeAnalyzer.SavePng(alignedHeadwear, Path.Combine(outfitDir, headwearOutName));
                    written.Add(headwearOutName);
                }
            }

            // Cell 3 -> optional back accessory ONLY if cell has substantial non-empty content (>= 8% area)
            if (cells.Length > 3)
            {
                PixelBbox rawCell3 = SourceIntakeAnalyzer.ComputeSilhouetteMetrics(cells[3], out _, out _);
                float cellAreaRatio = (rawCell3.Width * rawCell3.Height) / (float)System.Math.Max(1, cells[3].Width * cells[3].Height);
                if (!rawCell3.IsEmpty && cellAreaRatio >= 0.08f)
                {
                    PixelBbox refBack = MeasureBitmapBounds(backFile);
                    using SKBitmap alignedBack = AlignOutfitPartToAnchor(cells[3], clean, refBack, canvas, out _, out _, out _, out _);
                    if (!SourceIntakeAnalyzer.ComputeSilhouetteMetrics(alignedBack, out _, out _).IsEmpty)
                    {
                        SourceIntakeAnalyzer.SavePng(alignedBack, Path.Combine(outfitDir, "01_outfit_back_acc.png"));
                        written.Add("01_outfit_back_acc.png");
                    }
                }
            }

            // Persist display metadata using AOT-safe JsonEncodedText escaping
            string metaJson = $"{{\n  \"id\": \"{JsonEncodedText.Encode(safeSkinId)}\",\n  \"name\": \"{JsonEncodedText.Encode(safeSkinName)}\"\n}}\n";
            File.WriteAllText(Path.Combine(outfitDir, "outfit.json"), metaJson, Encoding.UTF8);
        }
        finally
        {
            foreach (SKBitmap c in cells) c.Dispose();
        }

        if (written.Count == 0)
        {
            return new OutfitSwapAssemblyResult(
                false,
                safeSkinId,
                safeSkinName,
                Path.GetFullPath(outfitDir),
                Path.GetFullPath(eskinPath),
                written,
                armSplitX,
                "No replacement outfit layers were extracted from the 2x2 sheet.");
        }

        // Pack standalone incremental .eskin container if document.json already exists
        string docPath = Path.Combine(taskDirectory, "document.json");
        string packedMsg = string.Empty;
        if (File.Exists(docPath))
        {
            RigOperationResult packRes = Workspace.RigPipelineService.PackSkinPackage(
                taskDirectory,
                safeSkinId,
                safeSkinName,
                outfitDir,
                eskinPath,
                atlasFormat);
            packedMsg = $" {packRes.Message}";
        }

        return new OutfitSwapAssemblyResult(
            true,
            safeSkinId,
            safeSkinName,
            Path.GetFullPath(outfitDir),
            Path.GetFullPath(eskinPath),
            written,
            armSplitX,
            $"Assembled {written.Count} Pass-6 outfit layers into '{outfitDir}' (armSplitX={armSplitX}).{packedMsg}");
    }

    private static PixelBbox ResolveHeadCropBox(string taskDirectory, CanvasSize canvas, SKBitmap? faceBase)
    {
        // Prefer exact P1 whole_head layer if present so P5 matches P2/P3 1:1
        string[] wholeHeadDirs =
        [
            Path.Combine(taskDirectory, "p1_layers"),
            Path.Combine(taskDirectory, "passes", "p1"),
            Path.Combine(taskDirectory, "crops")
        ];
        foreach (string dir in wholeHeadDirs)
        {
            if (!Directory.Exists(dir)) continue;
            string? match = Directory.GetFiles(dir, "*.png")
                .FirstOrDefault(f => Path.GetFileName(f).Contains("whole_head", StringComparison.OrdinalIgnoreCase) &&
                                     !Path.GetFileName(f).StartsWith("_", StringComparison.Ordinal));
            if (match is not null)
            {
                using SKBitmap wh = SourceIntakeAnalyzer.DecodeAsRgba8888(match);
                PixelBbox whBounds = SourceIntakeAnalyzer.ComputeSilhouetteMetrics(wh, out _, out _);
                if (!whBounds.IsEmpty)
                {
                    return ComputeCappedHeadCropBox(whBounds, canvas);
                }
            }
        }

        if (faceBase is not null)
        {
            PixelBbox fb = SourceIntakeAnalyzer.ComputeSilhouetteMetrics(faceBase, out _, out _);
            if (!fb.IsEmpty)
            {
                int side = System.Math.Clamp((int)MathF.Ceiling(System.Math.Max(fb.Width, fb.Height) * 2.15f), 128, System.Math.Min(canvas.Width, canvas.Height));
                int cx = (int)MathF.Round(fb.Center.X);
                int cy = (int)MathF.Round(fb.Center.Y - (fb.Height * 0.10f));
                int x = System.Math.Clamp(cx - (side / 2), 0, System.Math.Max(0, canvas.Width - side));
                int y = System.Math.Clamp(cy - (side / 2), 0, System.Math.Max(0, canvas.Height - side));
                return new PixelBbox(x, y, side, side);
            }
        }

        int fallbackSide = System.Math.Min(canvas.Width, canvas.Height / 2);
        return new PixelBbox((canvas.Width - fallbackSide) / 2, 0, fallbackSide, fallbackSide);
    }

    private static string? FindTaskLayerFile(string verifiedDir, string rawDir, params string[] tokens)
    {
        string[] dirs = [verifiedDir, rawDir];
        foreach (string token in tokens)
        {
            foreach (string dir in dirs)
            {
                if (!Directory.Exists(dir)) continue;
                string? found = Directory.GetFiles(dir, "*.png")
                    .OrderBy(static f => f, StringComparer.OrdinalIgnoreCase)
                    .FirstOrDefault(f =>
                    {
                        string name = Path.GetFileNameWithoutExtension(f);
                        return !name.StartsWith("_", StringComparison.Ordinal) &&
                               name.Contains(token, StringComparison.OrdinalIgnoreCase) &&
                               !name.Contains("mouth_alt", StringComparison.OrdinalIgnoreCase);
                    });
                if (found is not null) return found;
            }
        }

        return null;
    }

    private static PixelBbox MeasureBitmapBounds(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return PixelBbox.Empty;
        using SKBitmap bmp = SourceIntakeAnalyzer.DecodeAsRgba8888(path);
        return SourceIntakeAnalyzer.ComputeSilhouetteMetrics(bmp, out _, out _);
    }

    private static PixelBbox TryMeasureTaskLayerBounds(string verifiedDir, string rawDir, params string[] tokens) =>
        MeasureBitmapBounds(FindTaskLayerFile(verifiedDir, rawDir, tokens));

    private static void PurifyRosyBlushAlpha(SKBitmap blush)
    {
        Span<byte> px = SourceIntakeAnalyzer.GetPixelSpan(blush);
        for (int i = 0; i < px.Length; i += 4)
        {
            byte a = px[i + 3];
            if (a == 0) continue;
            int r = px[i];
            int g = px[i + 1];
            int b = px[i + 2];
            int redExcess = r - g;
            if (redExcess <= 10)
            {
                // Strip any residual chroma-green / olive halo around soft blush edges
                px[i] = px[i + 1] = px[i + 2] = px[i + 3] = 0;
                continue;
            }

            // Reconstruct pure anime rosy-pink cheek pigment with smooth alpha proportional to redness
            float strength = System.Math.Clamp((redExcess - 10) / 55f, 0f, 1f);
            px[i] = 255;
            px[i + 1] = (byte)System.Math.Clamp(g, 118, 172);
            px[i + 2] = (byte)System.Math.Clamp(b, 138, 188);
            px[i + 3] = (byte)System.Math.Clamp((int)MathF.Round(a * strength * 0.82f), 0, 220);
        }
    }

    private static SKBitmap ShiftBitmap(SKBitmap src, int dx, int dy)
    {
        SKBitmap dst = new(new SKImageInfo(src.Width, src.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        Span<byte> dPx = SourceIntakeAnalyzer.GetPixelSpan(dst);
        dPx.Clear();
        ReadOnlySpan<byte> sPx = SourceIntakeAnalyzer.GetPixelSpan(src);
        int w = src.Width;
        int h = src.Height;
        for (int y = 0; y < h; y++)
        {
            int ny = y + dy;
            if ((uint)ny >= (uint)h) continue;
            for (int x = 0; x < w; x++)
            {
                int nx = x + dx;
                if ((uint)nx >= (uint)w) continue;
                int sIdx = ((y * w) + x) * 4;
                int dIdx = ((ny * w) + nx) * 4;
                dPx[dIdx] = sPx[sIdx];
                dPx[dIdx + 1] = sPx[sIdx + 1];
                dPx[dIdx + 2] = sPx[sIdx + 2];
                dPx[dIdx + 3] = sPx[sIdx + 3];
            }
        }

        return dst;
    }

    private static SKBitmap AlignOutfitPartToAnchor(
        SKBitmap cell,
        SKBitmap cleanRef,
        PixelBbox anchorBounds,
        CanvasSize canvas,
        out float uniformScale,
        out float offsetX,
        out float offsetY,
        out bool validTransform)
    {
        uniformScale = 1f;
        offsetX = 0f;
        offsetY = 0f;
        validTransform = false;

        // 1. Try SIFT/ORB similarity registration first when visual structure closely matches the original pose
        SKBitmap registered = RegisterQuadrantToReference(cleanRef, cell, out FeatureRegistrationResult reg, out double[]? fitted);
        if (reg.Applied && reg.InlierCount >= 14 && reg.EstimatedScale is >= 0.78f and <= 1.28f && fitted is { Length: 6 })
        {
            PixelBbox regBounds = SourceIntakeAnalyzer.ComputeSilhouetteMetrics(registered, out _, out _);
            if (!regBounds.IsEmpty && (anchorBounds.IsEmpty ||
                (MathF.Abs(regBounds.Center.X - anchorBounds.Center.X) <= canvas.Width * 0.18f &&
                 MathF.Abs(regBounds.Center.Y - anchorBounds.Center.Y) <= canvas.Height * 0.18f)))
            {
                uniformScale = MathF.Sqrt((float)((fitted[0] * fitted[0]) + (fitted[1] * fitted[1])));
                offsetX = (float)fitted[2];
                offsetY = (float)fitted[5];
                validTransform = uniformScale > 0.1f;
                return registered;
            }
        }

        registered.Dispose();

        // 2. Deterministic silhouette-anchored aspect-preserving fit (handles radically different costume designs/colors!)
        PixelBbox srcBounds = SourceIntakeAnalyzer.ComputeSilhouetteMetrics(cell, out _, out _);
        if (srcBounds.IsEmpty)
        {
            return new SKBitmap(new SKImageInfo(canvas.Width, canvas.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        }

        if (anchorBounds.IsEmpty)
        {
            uniformScale = canvas.Height / (float)System.Math.Max(1, cell.Height);
            validTransform = true;
            return LayerQaVerifier.ResampleMitchell(cell, canvas.Width, canvas.Height);
        }

        float scaleH = anchorBounds.Height / (float)System.Math.Max(1, srcBounds.Height);
        float scaleW = (anchorBounds.Width * 1.18f) / (float)System.Math.Max(1, srcBounds.Width);
        float scale = System.Math.Min(scaleH, scaleW);
        int dstW = System.Math.Clamp((int)MathF.Round(srcBounds.Width * scale), 1, canvas.Width);
        int dstH = System.Math.Clamp((int)MathF.Round(srcBounds.Height * scale), 1, canvas.Height);
        int dstX = System.Math.Clamp((int)MathF.Round(anchorBounds.Center.X - (dstW * 0.5f)), 0, System.Math.Max(0, canvas.Width - dstW));
        int dstY = System.Math.Clamp((int)MathF.Round(anchorBounds.Center.Y - (dstH * 0.5f)), 0, System.Math.Max(0, canvas.Height - dstH));

        uniformScale = scale;
        offsetX = dstX - (srcBounds.X * scale);
        offsetY = dstY - (srcBounds.Y * scale);
        validTransform = true;

        return PlaceScaledSubBitmap(cell, srcBounds, canvas, dstX, dstY, dstW, dstH);
    }

    private static SKBitmap AlignArmsWithSharedTransform(
        SKBitmap cell,
        SKBitmap cleanRef,
        PixelBbox refTorso,
        PixelBbox refArms,
        CanvasSize canvas,
        float sharedScale,
        float sharedOffsetX,
        float sharedOffsetY,
        bool hasSharedTransform)
    {
        PixelBbox srcBounds = SourceIntakeAnalyzer.ComputeSilhouetteMetrics(cell, out _, out _);
        if (srcBounds.IsEmpty)
        {
            return new SKBitmap(new SKImageInfo(canvas.Width, canvas.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        }

        if (hasSharedTransform && sharedScale > 0.1f)
        {
            int dstW = System.Math.Clamp((int)MathF.Round(srcBounds.Width * sharedScale), 1, canvas.Width);
            int dstH = System.Math.Clamp((int)MathF.Round(srcBounds.Height * sharedScale), 1, canvas.Height);
            float mappedX = (srcBounds.X * sharedScale) + sharedOffsetX;
            float mappedY = (srcBounds.Y * sharedScale) + sharedOffsetY;

            // Check whether Cell 1 was drawn in-place relative to Cell 0 (top near shoulder/collar line).
            // If drawn in-place, preserve exact Cell-0 shoulder lock; if drawn centered in the cell,
            // anchor horizontally to refArms center and vertically to shoulder top while keeping Cell-0 scale!
            float expectedTopY = !refArms.IsEmpty ? refArms.Y : (!refTorso.IsEmpty ? refTorso.Y : 0f);
            bool inPlaceVertical = refTorso.IsEmpty || MathF.Abs(mappedY - expectedTopY) <= refTorso.Height * 0.20f;
            float targetY = inPlaceVertical ? mappedY : expectedTopY;

            // Keep horizontal shoulder alignment to Cell 0, gently nudging inward only if a fingertip clips canvas edge
            float targetX = inPlaceVertical
                ? mappedX
                : (!refArms.IsEmpty ? refArms.Center.X - (dstW * 0.5f) : mappedX);

            int dstX = System.Math.Clamp((int)MathF.Round(targetX), 0, System.Math.Max(0, canvas.Width - dstW));
            int dstY = System.Math.Clamp((int)MathF.Round(targetY), 0, System.Math.Max(0, canvas.Height - dstH));
            return PlaceScaledSubBitmap(cell, srcBounds, canvas, dstX, dstY, dstW, dstH);
        }

        return AlignOutfitPartToAnchor(cell, cleanRef, refArms, canvas, out _, out _, out _, out _);
    }

    private static SKBitmap AlignHeadwearToAnchor(
        SKBitmap cell,
        SKBitmap cleanRef,
        PixelBbox refHeadwear,
        CanvasSize canvas)
    {
        PixelBbox srcBounds = SourceIntakeAnalyzer.ComputeSilhouetteMetrics(cell, out _, out _);
        if (srcBounds.IsEmpty)
        {
            return new SKBitmap(new SKImageInfo(canvas.Width, canvas.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        }

        if (refHeadwear.IsEmpty)
        {
            return AlignOutfitPartToAnchor(cell, cleanRef, refHeadwear, canvas, out _, out _, out _, out _);
        }

        // Scale headwear primarily by crown width (allowing extra vertical room for dangling ribbons/headbands)
        // and align top-center so cat ears stay exact original size and height!
        float scaleW = (refHeadwear.Width * 1.02f) / (float)System.Math.Max(1, srcBounds.Width);
        float scaleH = (refHeadwear.Height * 1.45f) / (float)System.Math.Max(1, srcBounds.Height);
        float scale = System.Math.Min(scaleW, scaleH);

        int dstW = System.Math.Clamp((int)MathF.Round(srcBounds.Width * scale), 1, canvas.Width);
        int dstH = System.Math.Clamp((int)MathF.Round(srcBounds.Height * scale), 1, canvas.Height);
        int dstX = System.Math.Clamp((int)MathF.Round(refHeadwear.Center.X - (dstW * 0.5f)), 0, System.Math.Max(0, canvas.Width - dstW));
        int dstY = System.Math.Clamp(refHeadwear.Y, 0, System.Math.Max(0, canvas.Height - dstH));
        return PlaceScaledSubBitmap(cell, srcBounds, canvas, dstX, dstY, dstW, dstH);
    }

    private static SKBitmap PlaceScaledSubBitmap(SKBitmap cell, PixelBbox srcBounds, CanvasSize canvas, int dstX, int dstY, int dstW, int dstH)
    {
        using SKBitmap tight = new(new SKImageInfo(srcBounds.Width, srcBounds.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        ReadOnlySpan<byte> sPx = SourceIntakeAnalyzer.GetPixelSpan(cell);
        Span<byte> tPx = SourceIntakeAnalyzer.GetPixelSpan(tight);
        int rowBytes = srcBounds.Width * 4;
        for (int y = 0; y < srcBounds.Height; y++)
        {
            int srcOff = (((srcBounds.Y + y) * cell.Width) + srcBounds.X) * 4;
            sPx.Slice(srcOff, rowBytes).CopyTo(tPx.Slice(y * rowBytes, rowBytes));
        }

        using SKBitmap resized = LayerQaVerifier.ResampleMitchell(tight, dstW, dstH);
        SKBitmap placed = new(new SKImageInfo(canvas.Width, canvas.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        Span<byte> pPx = SourceIntakeAnalyzer.GetPixelSpan(placed);
        pPx.Clear();

        ReadOnlySpan<byte> rPx = SourceIntakeAnalyzer.GetPixelSpan(resized);
        int dstRowBytes = dstW * 4;
        for (int y = 0; y < dstH; y++)
        {
            int off = (((dstY + y) * canvas.Width) + dstX) * 4;
            rPx.Slice(y * dstRowBytes, dstRowBytes).CopyTo(pPx.Slice(off, dstRowBytes));
        }

        return placed;
    }

    private static string SanitizeId(string raw)
    {
        StringBuilder sb = new();
        foreach (char ch in raw.ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(ch) || ch == '_') sb.Append(ch);
            else if (ch is '-' or ' ') sb.Append('_');
        }

        string s = sb.ToString().Trim('_');
        return string.IsNullOrEmpty(s) ? "outfit_alt" : s;
    }

    private static int FindEmptiestCenterColumn(ReadOnlySpan<byte> rgba, int w, int h)
    {
        int minX = w;
        int maxX = -1;
        for (int y = 0; y < h; y++)
        {
            int rowBase = y * w * 4;
            for (int x = 0; x < w; x++)
            {
                if (rgba[rowBase + (x * 4) + 3] > 24)
                {
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                }
            }
        }

        if (maxX <= minX)
        {
            return w / 2;
        }

        int span = maxX - minX;
        int searchStart = minX + (int)(span * 0.30f);
        int searchEnd = minX + (int)(span * 0.70f);
        int mid = (minX + maxX) / 2;

        long bestSum = long.MaxValue;
        int bestX = mid;

        for (int x = searchStart; x <= searchEnd; x++)
        {
            long colAlpha = 0;
            for (int y = 0; y < h; y++)
            {
                colAlpha += rgba[((y * w) + x) * 4 + 3];
            }

            // Tie-break toward exact geometric midpoint
            if (colAlpha < bestSum || (colAlpha == bestSum && System.Math.Abs(x - mid) < System.Math.Abs(bestX - mid)))
            {
                bestSum = colAlpha;
                bestX = x;
            }
        }

        return bestX;
    }

    /// <summary>
    /// Slices a cols x rows Live2D batch component sheet (e.g. 2x2 grid on flat chroma green #00FF00),
    /// automatically locating thin dark crosshair divider lines, trimming divider margins, and applying
    /// algebraic chroma-green keying + color-unmultiplied green despill (preserving white lace, skin,
    /// gold, pink, and blue/violet art without green fringes or enclosed loop holes).
    /// </summary>
    public static SKBitmap[] SliceGridAndKeyChroma(SKBitmap sheet, int cols = 2, int rows = 2, int borderTrimPx = 8)
    {
        int w = sheet.Width;
        int h = sheet.Height;
        ReadOnlySpan<byte> px = SourceIntakeAnalyzer.GetPixelSpan(sheet);

        int[] xSplits = new int[cols + 1];
        int[] ySplits = new int[rows + 1];
        xSplits[0] = 0;
        xSplits[cols] = w;
        ySplits[0] = 0;
        ySplits[rows] = h;

        for (int c = 1; c < cols; c++)
        {
            int approx = (w * c) / cols;
            int search = System.Math.Max(12, w / 16);
            xSplits[c] = FindDarkestVerticalLine(px, w, h, System.Math.Max(2, approx - search), System.Math.Min(w - 3, approx + search));
        }

        for (int r = 1; r < rows; r++)
        {
            int approx = (h * r) / rows;
            int search = System.Math.Max(12, h / 16);
            ySplits[r] = FindDarkestHorizontalLine(px, w, h, System.Math.Max(2, approx - search), System.Math.Min(h - 3, approx + search));
        }

        SKBitmap[] results = new SKBitmap[cols * rows];
        int idx = 0;
        for (int r = 0; r < rows; r++)
        {
            for (int c = 0; c < cols; c++)
            {
                int x0 = System.Math.Clamp(xSplits[c] + borderTrimPx, 0, w - 1);
                int y0 = System.Math.Clamp(ySplits[r] + borderTrimPx, 0, h - 1);
                int x1 = System.Math.Clamp(xSplits[c + 1] - borderTrimPx, x0 + 1, w);
                int y1 = System.Math.Clamp(ySplits[r + 1] - borderTrimPx, y0 + 1, h);

                int cw = x1 - x0;
                int ch = y1 - y0;
                SKBitmap cell = new(new SKImageInfo(cw, ch, SKColorType.Rgba8888, SKAlphaType.Unpremul));
                Span<byte> dst = SourceIntakeAnalyzer.GetPixelSpan(cell);

                int rowBytes = cw * 4;
                for (int y = 0; y < ch; y++)
                {
                    int srcOff = (((y0 + y) * w) + x0) * 4;
                    px.Slice(srcOff, rowBytes).CopyTo(dst.Slice(y * rowBytes, rowBytes));
                }

                ApplyChromaKeyAndDespill(cell);
                results[idx++] = cell;
            }
        }

        return results;
    }

    /// <summary>
    /// Algebraic chroma-green keyer + edge unmultiplication + green despill for flat studio #00FF00 sheets.
    /// Falls back to border-seeded solid matte stripping when the border is not green-dominant.
    /// </summary>
    public static void ApplyChromaKeyAndDespill(SKBitmap bitmap)
    {
        int w = bitmap.Width;
        int h = bitmap.Height;
        Span<byte> px = SourceIntakeAnalyzer.GetPixelSpan(bitmap);

        // Sample border to verify whether background is chroma green
        long sumR = 0, sumG = 0, sumB = 0;
        int samples = 0;
        for (int x = 0; x < w; x += System.Math.Max(1, w / 64))
        {
            int top = x * 4;
            int bot = (((h - 1) * w) + x) * 4;
            sumR += px[top] + px[bot];
            sumG += px[top + 1] + px[bot + 1];
            sumB += px[top + 2] + px[bot + 2];
            samples += 2;
        }

        if (samples == 0)
        {
            return;
        }

        float avgR = sumR / (float)samples;
        float avgG = sumG / (float)samples;
        float avgB = sumB / (float)samples;

        bool isGreenChroma = avgG > 140f && (avgG - System.Math.Max(avgR, avgB)) > 70f;
        if (!isGreenChroma)
        {
            BackgroundType bg = SourceIntakeAnalyzer.ClassifyBackground(bitmap, out byte br, out byte bgC, out byte bb);
            if (bg == BackgroundType.SolidStudioMatte)
            {
                SourceIntakeAnalyzer.StripSolidBackgroundWithUnmultiply(bitmap, br, bgC, bb);
            }

            return;
        }

        const float lowThresh = 0.045f;
        const float highThresh = 0.78f;
        const float invSpan = 1f / (highThresh - lowThresh);

        for (int i = 0; i < px.Length; i += 4)
        {
            float r = px[i] / 255f;
            float g = px[i + 1] / 255f;
            float b = px[i + 2] / 255f;
            float aIn = px[i + 3] / 255f;
            if (aIn <= 0.01f)
            {
                px[i] = px[i + 1] = px[i + 2] = px[i + 3] = 0;
                continue;
            }

            float rbMax = MathF.Max(r, b);
            float greenExcess = g - rbMax;

            if (greenExcess >= highThresh)
            {
                px[i] = px[i + 1] = px[i + 2] = px[i + 3] = 0;
                continue;
            }

            if (greenExcess > lowThresh)
            {
                float alpha = System.Math.Clamp(1f - ((greenExcess - lowThresh) * invSpan), 0f, 1f) * aIn;
                if (alpha <= 0.04f)
                {
                    px[i] = px[i + 1] = px[i + 2] = px[i + 3] = 0;
                    continue;
                }

                // Unmultiply (0, 1, 0) chroma matte and clamp residual green spill <= max(r, b)
                float invA = 1f / MathF.Max(alpha, 0.12f);
                float rFg = System.Math.Clamp(r * invA, 0f, 1f);
                float bFg = System.Math.Clamp(b * invA, 0f, 1f);
                float gUnmul = (g - (1f - alpha)) * invA;
                float gFg = System.Math.Clamp(MathF.Min(gUnmul, MathF.Max(rFg, bFg)), 0f, 1f);

                px[i] = (byte)System.Math.Clamp((int)MathF.Round(rFg * 255f), 0, 255);
                px[i + 1] = (byte)System.Math.Clamp((int)MathF.Round(gFg * 255f), 0, 255);
                px[i + 2] = (byte)System.Math.Clamp((int)MathF.Round(bFg * 255f), 0, 255);
                px[i + 3] = alpha >= 0.985f ? (byte)255 : (byte)System.Math.Clamp((int)MathF.Round(alpha * 255f), 0, 255);
            }
            else if (greenExcess > 0.015f)
            {
                // Mild edge despill on opaque border pixels touching chroma green
                float gDespill = MathF.Min(g, rbMax + 0.015f);
                px[i + 1] = (byte)System.Math.Clamp((int)MathF.Round(gDespill * 255f), 0, 255);
            }
        }
    }

    /// <summary>
    /// Aspect-preserving feature-based similarity registration (SIFT/ORB + Lowe ratio 0.75 + RANSAC
    /// EstimateAffinePartial2D) warping an arbitrarily sized/zoomed quadrant directly onto the full
    /// reference canvas coordinate space. When a tiny part (brows, nose/mouth, lashes, highlights)
    /// lacks keypoints, optionally borrows <paramref name="fallbackAffine2x3"/> from a high-inlier sibling quadrant.
    /// </summary>
    public static SKBitmap RegisterQuadrantToReference(
        SKBitmap reference,
        SKBitmap quadrant,
        out FeatureRegistrationResult result,
        out double[]? fittedAffine2x3,
        double[]? fallbackAffine2x3 = null)
    {
        int refW = reference.Width;
        int refH = reference.Height;
        int qW = quadrant.Width;
        int qH = quadrant.Height;
        fittedAffine2x3 = null;

        try
        {
            using Mat refGray = ToGrayscaleMat(reference, alphaMaskOnly: false);
            using Mat qGray = ToGrayscaleMat(quadrant, alphaMaskOnly: false);
            using Mat qMask = ToAlphaMaskMat(quadrant);

            if (Cv2.CountNonZero(qMask) < 32)
            {
                result = new FeatureRegistrationResult(false, 0, 1f, 0f, 0f, "Quadrant is nearly empty.");
                return fallbackAffine2x3 is not null
                    ? WarpPremulWithAffine(quadrant, refW, refH, fallbackAffine2x3)
                    : LayerQaVerifier.ResampleMitchell(quadrant, refW, refH);
            }

            using Feature2D detector = TryCreateSiftOrOrb(out NormTypes normType, nFeatures: 4000);
            using Mat refDesc = new();
            using Mat qDesc = new();
            detector.DetectAndCompute(refGray, null, out KeyPoint[] refKps, refDesc);
            detector.DetectAndCompute(qGray, qMask, out KeyPoint[] qKps, qDesc);

            List<Point2f> srcPts = [];
            List<Point2f> dstPts = [];
            if (refKps.Length >= 8 && qKps.Length >= 8 && !refDesc.Empty() && !qDesc.Empty())
            {
                using BFMatcher matcher = new(normType, crossCheck: false);
                DMatch[][] knn = matcher.KnnMatch(qDesc, refDesc, k: 2);
                foreach (DMatch[] pair in knn)
                {
                    if (pair.Length == 2 && pair[0].Distance < 0.78f * pair[1].Distance)
                    {
                        srcPts.Add(qKps[pair[0].QueryIdx].Pt);
                        dstPts.Add(refKps[pair[0].TrainIdx].Pt);
                    }
                }
            }

            Mat? affine = null;
            int inlierCount = 0;
            float scale = 1f;
            double tx = 0, ty = 0;

            if (srcPts.Count >= 8)
            {
                using Mat inliers = new();
                affine = Cv2.EstimateAffinePartial2D(
                    InputArray.Create(srcPts),
                    InputArray.Create(dstPts),
                    inliers,
                    RobustEstimationAlgorithms.RANSAC,
                    ransacReprojThreshold: 4.5,
                    maxIters: 4000);

                if (affine is not null && !affine.Empty())
                {
                    inlierCount = Cv2.CountNonZero(inliers);
                    double a00 = affine.At<double>(0, 0);
                    double a10 = affine.At<double>(1, 0);
                    tx = affine.At<double>(0, 2);
                    ty = affine.At<double>(1, 2);
                    scale = (float)System.Math.Sqrt((a00 * a00) + (a10 * a10));
                }
            }

            using (affine)
            {
                if (affine is not null && !affine.Empty() && inlierCount >= 8 && scale >= 0.15f && scale <= 6.5f)
                {
                    fittedAffine2x3 =
                    [
                        affine.At<double>(0, 0), affine.At<double>(0, 1), affine.At<double>(0, 2),
                        affine.At<double>(1, 0), affine.At<double>(1, 1), affine.At<double>(1, 2),
                    ];
                    result = new FeatureRegistrationResult(true, inlierCount, scale, (float)tx, (float)ty, $"Registered quadrant ({qW}x{qH} -> {refW}x{refH}, scale={scale:F3}, shift=({tx:F1},{ty:F1}), inliers={inlierCount}).");
                    return WarpPremulWithAffine(quadrant, refW, refH, fittedAffine2x3);
                }
            }

            if (fallbackAffine2x3 is { Length: 6 })
            {
                float fScale = (float)System.Math.Sqrt((fallbackAffine2x3[0] * fallbackAffine2x3[0]) + (fallbackAffine2x3[3] * fallbackAffine2x3[3]));
                result = new FeatureRegistrationResult(true, inlierCount, fScale, (float)fallbackAffine2x3[2], (float)fallbackAffine2x3[5], $"Borrowed sibling grid transform (own inliers={inlierCount}, scale={fScale:F3}, shift=({fallbackAffine2x3[2]:F1},{fallbackAffine2x3[5]:F1})).");
                return WarpPremulWithAffine(quadrant, refW, refH, fallbackAffine2x3);
            }

            result = new FeatureRegistrationResult(false, inlierCount, scale, (float)tx, (float)ty, $"Fallback to uniform resize (inliers={inlierCount}, matches={srcPts.Count}).");
            return LayerQaVerifier.ResampleMitchell(quadrant, refW, refH);
        }
        catch (Exception ex)
        {
            result = new FeatureRegistrationResult(false, 0, 1f, 0f, 0f, $"Quadrant registration error: {ex.Message}");
            return fallbackAffine2x3 is not null
                ? WarpPremulWithAffine(quadrant, refW, refH, fallbackAffine2x3)
                : LayerQaVerifier.ResampleMitchell(quadrant, refW, refH);
        }
    }

    public static SKBitmap RegisterQuadrantToReference(
        SKBitmap reference,
        SKBitmap quadrant,
        out FeatureRegistrationResult result) =>
        RegisterQuadrantToReference(reference, quadrant, out result, out _, fallbackAffine2x3: null);

    public static SKBitmap WarpPremulWithAffine(SKBitmap quadrant, int refW, int refH, double[] affine2x3)
    {
        using SKBitmap qPremul = SourceIntakeAnalyzer.ConvertToRgba8888Premul(quadrant);
        byte[] srcBytes = SourceIntakeAnalyzer.GetPixelSpan(qPremul).ToArray();
        using Mat srcMat = Mat.FromPixelData(quadrant.Height, quadrant.Width, MatType.CV_8UC4, srcBytes);
        using Mat dstMat = new(refH, refW, MatType.CV_8UC4);
        using Mat affine = new(2, 3, MatType.CV_64FC1);
        affine.Set(0, 0, affine2x3[0]);
        affine.Set(0, 1, affine2x3[1]);
        affine.Set(0, 2, affine2x3[2]);
        affine.Set(1, 0, affine2x3[3]);
        affine.Set(1, 1, affine2x3[4]);
        affine.Set(1, 2, affine2x3[5]);

        Cv2.WarpAffine(
            srcMat,
            dstMat,
            affine,
            new Size(refW, refH),
            InterpolationFlags.Cubic,
            BorderTypes.Constant,
            Scalar.All(0));

        using SKBitmap warpedPremul = new(new SKImageInfo(refW, refH, SKColorType.Rgba8888, SKAlphaType.Premul));
        byte[] warpedBytes = new byte[refW * refH * 4];
        System.Runtime.InteropServices.Marshal.Copy(dstMat.Data, warpedBytes, 0, warpedBytes.Length);
        warpedBytes.CopyTo(SourceIntakeAnalyzer.GetPixelSpan(warpedPremul));
        return SourceIntakeAnalyzer.ConvertToRgba8888Unpremul(warpedPremul);
    }

    /// <summary>
    /// Softly masks a layer to a dilated guide silhouette (e.g. restricting P3 side hair or P2 face neck
    /// to P1 whole_head's clean silhouette so crop-edge rear hair chops and neck stubs disappear smoothly).
    /// </summary>
    public static void MaskLayerToGuideSilhouette(SKBitmap targetLayer, SKBitmap guideSilhouette, int dilatePx = 6, int featherPx = 4)
    {
        int w = targetLayer.Width;
        int h = targetLayer.Height;
        if (guideSilhouette.Width != w || guideSilhouette.Height != h)
        {
            return;
        }

        using Mat guideMask = ToAlphaMaskMat(guideSilhouette);
        using Mat dilated = new();
        if (dilatePx > 0)
        {
            using Mat k = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size((dilatePx * 2) + 1, (dilatePx * 2) + 1));
            Cv2.Dilate(guideMask, dilated, k);
        }
        else
        {
            guideMask.CopyTo(dilated);
        }

        using Mat soft = new();
        int blurSize = ((System.Math.Max(1, featherPx)) * 2) + 1;
        Cv2.GaussianBlur(dilated, soft, new Size(blurSize, blurSize), 0);

        byte[] maskBytes = new byte[w * h];
        System.Runtime.InteropServices.Marshal.Copy(soft.Data, maskBytes, 0, maskBytes.Length);
        Span<byte> px = SourceIntakeAnalyzer.GetPixelSpan(targetLayer);
        for (int p = 0; p < maskBytes.Length; p++)
        {
            int idx = (p * 4) + 3;
            byte a = px[idx];
            if (a == 0) continue;
            byte m = maskBytes[p];
            if (m < 255)
            {
                int na = (a * m) / 255;
                px[idx] = na <= 3 ? (byte)0 : (byte)na;
            }
        }
    }

    /// <summary>
    /// Removes stray eyebrow strokes accidentally included above the eyelid crease in a P4 lashes layer
    /// by zeroing pixels strictly above each eye's expanded sclera top boundary (minus crease allowance).
    /// </summary>
    public static void TrimAboveEyeLashesUsingSclera(SKBitmap lashesLayer, SKBitmap scleraLayer, float creaseAllowanceRatio = 0.65f)
    {
        int w = lashesLayer.Width;
        int h = lashesLayer.Height;
        if (scleraLayer.Width != w || scleraLayer.Height != h)
        {
            return;
        }

        PixelBbox scleraBounds = SourceIntakeAnalyzer.ComputeSilhouetteMetrics(scleraLayer, out _, out _);
        if (scleraBounds.IsEmpty)
        {
            return;
        }

        // Compute per-column top of sclera so tilted anime eyes trim cleanly along the exact eye tilt!
        ReadOnlySpan<byte> sPx = SourceIntakeAnalyzer.GetPixelSpan(scleraLayer);
        int[] colTop = new int[w];
        Array.Fill(colTop, -1);
        for (int x = scleraBounds.X; x < scleraBounds.Right; x++)
        {
            for (int y = scleraBounds.Y; y < scleraBounds.Bottom; y++)
            {
                if (sPx[((y * w) + x) * 4 + 3] > 32)
                {
                    colTop[x] = y;
                    break;
                }
            }
        }

        int padX = System.Math.Max(8, (int)MathF.Round(scleraBounds.Width * 0.25f));
        int allowanceY = System.Math.Max(6, (int)MathF.Round(scleraBounds.Height * creaseAllowanceRatio));
        Span<byte> lPx = SourceIntakeAnalyzer.GetPixelSpan(lashesLayer);

        for (int x = 0; x < w; x++)
        {
            // Find nearest column with sclera pixels within horizontal eye range
            int nearestTop = -1;
            int bestDist = padX + 1;
            int x0 = System.Math.Max(scleraBounds.X, x - padX);
            int x1 = System.Math.Min(scleraBounds.Right - 1, x + padX);
            for (int sx = x0; sx <= x1; sx++)
            {
                if (colTop[sx] >= 0)
                {
                    int d = System.Math.Abs(sx - x);
                    if (d < bestDist)
                    {
                        bestDist = d;
                        nearestTop = colTop[sx];
                    }
                }
            }

            if (nearestTop < 0)
            {
                // Far outside eye horizontal range -> clear stray debris
                for (int y = 0; y < h; y++)
                {
                    lPx[((y * w) + x) * 4 + 3] = 0;
                }
            }
            else
            {
                int cutY = System.Math.Max(0, nearestTop - allowanceY);
                for (int y = 0; y < cutY; y++)
                {
                    lPx[((y * w) + x) * 4 + 3] = 0;
                }
            }
        }
    }

    private static int FindDarkestVerticalLine(ReadOnlySpan<byte> rgba, int w, int h, int xMin, int xMax)
    {
        long bestLuma = long.MaxValue;
        int bestX = (xMin + xMax) / 2;
        int stepY = System.Math.Max(1, h / 128);
        for (int x = xMin; x <= xMax; x++)
        {
            long sum = 0;
            for (int y = 0; y < h; y += stepY)
            {
                int idx = ((y * w) + x) * 4;
                sum += rgba[idx] + rgba[idx + 1] + rgba[idx + 2];
            }

            if (sum < bestLuma)
            {
                bestLuma = sum;
                bestX = x;
            }
        }

        return bestX;
    }

    private static int FindDarkestHorizontalLine(ReadOnlySpan<byte> rgba, int w, int h, int yMin, int yMax)
    {
        long bestLuma = long.MaxValue;
        int bestY = (yMin + yMax) / 2;
        int stepX = System.Math.Max(1, w / 128);
        for (int y = yMin; y <= yMax; y++)
        {
            long sum = 0;
            for (int x = 0; x < w; x += stepX)
            {
                int idx = ((y * w) + x) * 4;
                sum += rgba[idx] + rgba[idx + 1] + rgba[idx + 2];
            }

            if (sum < bestLuma)
            {
                bestLuma = sum;
                bestY = y;
            }
        }

        return bestY;
    }

    private static Feature2D TryCreateSiftOrOrb(out NormTypes normType, int nFeatures = 1200)
    {
        try
        {
            normType = NormTypes.L2;
            return OpenCvSharp.Features2D.SIFT.Create(nFeatures: nFeatures);
        }
        catch
        {
            normType = NormTypes.Hamming;
            return ORB.Create(nFeatures: System.Math.Max(1500, nFeatures));
        }
    }

    private static Mat ToGrayscaleMat(SKBitmap bitmap, bool alphaMaskOnly)
    {
        int w = bitmap.Width;
        int h = bitmap.Height;
        ReadOnlySpan<byte> px = SourceIntakeAnalyzer.GetPixelSpan(bitmap);
        byte[] gray = new byte[w * h];
        for (int i = 0, p = 0; i < gray.Length; i++, p += 4)
        {
            float a = px[p + 3] / 255f;
            float val = alphaMaskOnly
                ? px[p + 3]
                : ((0.299f * px[p]) + (0.587f * px[p + 1]) + (0.114f * px[p + 2])) * a;
            gray[i] = (byte)System.Math.Clamp((int)MathF.Round(val), 0, 255);
        }

        Mat mat = new(h, w, MatType.CV_8UC1);
        System.Runtime.InteropServices.Marshal.Copy(gray, 0, mat.Data, gray.Length);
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
            mask[i] = px[p + 3] > 24 ? (byte)255 : (byte)0;
        }

        Mat mat = new(h, w, MatType.CV_8UC1);
        System.Runtime.InteropServices.Marshal.Copy(mask, 0, mat.Data, mask.Length);
        return mat;
    }
}
