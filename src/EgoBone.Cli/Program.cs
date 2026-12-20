using System.Text.Json;
using System.Text.Json.Serialization;
using ConsoleAppFramework;
using EgoBone.Core.Intake;
using EgoBone.Core.Math;
using EgoBone.Core.Models;
using EgoBone.Core.Pipeline;
using EgoBone.Core.Workspace;
using EgoBone.Exporters.Live2D;
using EgoBone.Exporters.Spine;
using SkiaSharp;

ConsoleApp.ConsoleAppBuilder app = ConsoleApp.Create();
app.Add<EgoBoneCommands>();
app.Run(args);

/// <summary>
/// Source-generated AOT-compatible JSON context for CLI-specific responses.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(SpineExportResult))]
[JsonSerializable(typeof(PsdExportCliResult))]
[JsonSerializable(typeof(SplitLrCliResult))]
internal partial class CliJsonContext : JsonSerializerContext;

internal sealed record PsdExportCliResult(bool Success, string OutputPsdPath, int LayerCount);
internal sealed record SplitLrCliResult(bool Success, int SplitColumnX, string OutputViewerLeftR, string OutputViewerRightL);

internal sealed class EgoBoneCommands
{
    /// <summary>
    /// Step-0 deterministic intake analysis: detects background matte, sniffs PNG tags, classifies framing, and emits layer_jobs.json + batch_4pass_plan.json + HANDOFF_PROMPT.md.
    /// </summary>
    [Command("plan")]
    public void Plan(
        [Argument] string input,
        string workspace = "./workspace",
        string? taskId = null,
        string? includeLayers = null,
        string? excludeLayers = null,
        bool batch4Pass = true,
        bool withExpressions = true,
        string? outfitTheme = null,
        bool json = false)
    {
        SourceIntakeOptions options = new();
        if (!string.IsNullOrWhiteSpace(includeLayers))
        {
            foreach (string item in includeLayers.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                options.IncludeOptionalLayers.Add(item);
            }
        }

        if (!string.IsNullOrWhiteSpace(excludeLayers))
        {
            foreach (string item in excludeLayers.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                options.ExcludeOptionalLayers.Add(item);
            }
        }

        TaskPlanManifest manifest = RigPipelineService.PlanTask(input, workspace, taskId, options);
        string? batchPlanPath = batch4Pass
            ? Live2DBatchSplitToolkit.Write4PassBatchPlan(manifest.TaskDirectory, manifest.Canvas, withExpressions, outfitTheme)
            : null;
        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(manifest, EgoJsonContext.Default.TaskPlanManifest));
        }
        else
        {
            Console.WriteLine($"Planned task '{manifest.TaskId}' in '{manifest.TaskDirectory}'");
            Console.WriteLine($"  Canvas: {manifest.Canvas.Width}x{manifest.Canvas.Height} | Background: {manifest.Background} | Framing: {manifest.Framing}");
            Console.WriteLine($"  Root Origin (px): ({manifest.RootOriginImagePx.X:F1}, {manifest.RootOriginImagePx.Y:F1}) | Jobs: {manifest.Jobs.Count}");
            if (batchPlanPath is not null)
            {
                Console.WriteLine($"  4-Pass Batch Split Plan: {batchPlanPath}");
            }

            Console.WriteLine($"  Next: {manifest.NextAction}");
        }
    }

    /// <summary>
    /// Extracts a 1536x1536 upscaled square crop for P2/P3 head passes (height capped at 1.25x width) or P4 tight eye pass (1.4x eye-pair width).
    /// </summary>
    [Command("crop-pass")]
    public void CropPass(
        [Argument] string sourceImage,
        [Argument] string guideLayerImage,
        string output,
        string kind = "head",
        int size = 1536,
        bool json = false)
    {
        using SKBitmap guide = SourceIntakeAnalyzer.DecodeAsRgba8888(guideLayerImage);
        CanvasSize canvas = new(guide.Width, guide.Height);
        PixelBbox bounds = SourceIntakeAnalyzer.ComputeSilhouetteMetrics(guide, out _, out _);
        PixelBbox cropBox = string.Equals(kind, "eyes", StringComparison.OrdinalIgnoreCase)
            ? Live2DBatchSplitToolkit.ComputeEyeCropBox(bounds, canvas)
            : Live2DBatchSplitToolkit.ComputeCappedHeadCropBox(bounds, canvas);

        CropWindowSpec spec = Live2DBatchSplitToolkit.ExportUpscaledCrop(sourceImage, cropBox, output, kind, size);
        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(spec, EgoJsonContext.Default.CropWindowSpec));
        }
        else
        {
            Console.WriteLine($"Exported {kind} crop ({cropBox.X},{cropBox.Y},{cropBox.Width}x{cropBox.Height} -> {size}x{size}) to '{spec.CroppedImagePath}'");
        }
    }

    /// <summary>
    /// Splits a paired symmetric eye/brow layer at the emptiest vertical column near center into character-right (_R, viewer-left) and character-left (_L, viewer-right) PNGs.
    /// </summary>
    [Command("split-lr")]
    public void SplitLeftRight(
        [Argument] string pairedImage,
        string outR,
        string outL,
        bool json = false)
    {
        using SKBitmap paired = SourceIntakeAnalyzer.DecodeAsRgba8888(pairedImage);
        (SKBitmap viewerLeftR, SKBitmap viewerRightL, int splitX) = Live2DBatchSplitToolkit.SplitLeftRightAtEmptiestColumn(paired);
        using (viewerLeftR)
        using (viewerRightL)
        {
            SourceIntakeAnalyzer.SavePng(viewerLeftR, outR);
            SourceIntakeAnalyzer.SavePng(viewerRightL, outL);
        }

        SplitLrCliResult res = new(true, splitX, Path.GetFullPath(outR), Path.GetFullPath(outL));
        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(res, CliJsonContext.Default.SplitLrCliResult));
        }
        else
        {
            Console.WriteLine($"Split at column x={splitX} -> R(viewer-left): '{res.OutputViewerLeftR}', L(viewer-right): '{res.OutputViewerRightL}'");
        }
    }

    /// <summary>
    /// Slices a cols x rows chroma-keyed batch grid sheet, applies algebraic green despill,
    /// and registers each quadrant onto referenceImage using SIFT/ORB + RANSAC similarity fitting.
    /// Pass --joint-register for eye kits (P4) to composite cells 0..2 into a full eye pair for SIFT + bbox alignment.
    /// </summary>
    [Command("slice-grid")]
    public void SliceGrid(
        [Argument] string sheetImage,
        [Argument] string referenceImage,
        [Argument] string outputDir,
        string names,
        int cols = 2,
        int rows = 2,
        int trim = 8,
        bool jointRegister = false,
        string? guideMaskImage = null,
        string? pasteCrop = null,
        string? fullCanvas = null)
    {
        string[] layerNames = names.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Directory.CreateDirectory(outputDir);

        PixelBbox? cropBox = null;
        CanvasSize? fullSize = null;
        if (!string.IsNullOrWhiteSpace(pasteCrop) && !string.IsNullOrWhiteSpace(fullCanvas))
        {
            int[] cp = [.. pasteCrop.Split(',').Select(int.Parse)];
            int[] fc = [.. fullCanvas.Split(',').Select(int.Parse)];
            cropBox = new PixelBbox(cp[0], cp[1], cp[2], cp[3]);
            fullSize = new CanvasSize(fc[0], fc[1]);
        }

        using SKBitmap sheet = SourceIntakeAnalyzer.DecodeAsRgba8888(sheetImage);
        using SKBitmap reference = SourceIntakeAnalyzer.DecodeAsRgba8888(referenceImage);
        SKBitmap[] cells = Live2DBatchSplitToolkit.SliceGridAndKeyChroma(sheet, cols, rows, trim);

        // Optional Joint Registration for multi-part eye kits (sclera + iris + lashes share one exact transform!)
        if (jointRegister && cells.Length >= 3)
        {
            int cw = cells[0].Width;
            int ch = cells[0].Height;
            using SKBitmap jointPremul = new(new SKImageInfo(cw, ch, SKColorType.Rgba8888, SKAlphaType.Premul));
            using (SKCanvas jc = new(jointPremul))
            {
                jc.Clear(SKColors.Transparent);
                // Composite sclera (0) + iris (1) + lashes (2) into full reconstructed eye pair
                for (int k = 0; k < 3; k++)
                {
                    using SKBitmap p = SourceIntakeAnalyzer.ConvertToRgba8888Premul(cells[k]);
                    jc.DrawBitmap(p, 0, 0);
                }
            }

            using SKBitmap jointUnpremul = SourceIntakeAnalyzer.ConvertToRgba8888Unpremul(jointPremul);
            using SKBitmap jointWarped = Live2DBatchSplitToolkit.RegisterQuadrantToReference(
                reference,
                jointUnpremul,
                out FeatureRegistrationResult jointReg,
                out double[]? jointAff);

            if ((!jointReg.Applied || jointAff is null) && !string.IsNullOrWhiteSpace(guideMaskImage) && File.Exists(guideMaskImage) && cropBox is { } gcb)
            {
                // Deterministic bounding-box similarity alignment from reconstructed eye pair onto exact P2 eye bounds in crop space
                using SKBitmap fullGuide = SourceIntakeAnalyzer.DecodeAsRgba8888(guideMaskImage);
                PixelBbox fullEyeBounds = SourceIntakeAnalyzer.ComputeSilhouetteMetrics(fullGuide, out _, out _);
                PixelBbox qBounds = SourceIntakeAnalyzer.ComputeSilhouetteMetrics(jointUnpremul, out _, out _);
                if (!fullEyeBounds.IsEmpty && !qBounds.IsEmpty)
                {
                    // Map full-canvas P2 eye bounds into reference (1536x1536) crop coordinates
                    float sxCrop = reference.Width / (float)gcb.Width;
                    float syCrop = reference.Height / (float)gcb.Height;
                    float refEyeX = (fullEyeBounds.X - gcb.X) * sxCrop;
                    float refEyeY = (fullEyeBounds.Y - gcb.Y) * syCrop;
                    float refEyeW = fullEyeBounds.Width * sxCrop;
                    float refEyeH = fullEyeBounds.Height * syCrop;

                    // Trim top brow stroke off qBounds by using sclera (cell 0) + iris (cell 1) vertical bounds for exact eye scale!
                    PixelBbox scleraBounds = SourceIntakeAnalyzer.ComputeSilhouetteMetrics(cells[0], out _, out _);
                    PixelBbox irisBounds = SourceIntakeAnalyzer.ComputeSilhouetteMetrics(cells[1], out _, out _);
                    PixelBbox coreEye = scleraBounds.Union(irisBounds);
                    if (!coreEye.IsEmpty)
                    {
                        float s = (refEyeW * 0.88f) / System.Math.Max(1f, coreEye.Width);
                        float qCx = coreEye.Center.X;
                        float qCy = coreEye.Center.Y;
                        float rCx = refEyeX + (refEyeW * 0.50f);
                        float rCy = refEyeY + (refEyeH * 0.56f);
                        float tx = rCx - (qCx * s);
                        float ty = rCy - (qCy * s);
                        jointAff = [s, 0.0, tx, 0.0, s, ty];
                        jointReg = new FeatureRegistrationResult(true, 0, s, tx, ty, $"Locked joint P4 eye kit to P2 eye bounds (scale={s:F3}, shift=({tx:F1},{ty:F1})).");
                    }
                }
            }

            Console.WriteLine($"[JOINT] Applied={jointReg.Applied} Inliers={jointReg.InlierCount} Scale={jointReg.EstimatedScale:F3} Shift=({jointReg.ShiftX:F1},{jointReg.ShiftY:F1}) — {jointReg.Notes}");

            double[] resolvedAff = jointAff ?? [reference.Width / (double)cw, 0.0, 0.0, 0.0, reference.Height / (double)ch, 0.0];
            for (int i = 0; i < cells.Length; i++)
            {
                string layerName = i < layerNames.Length ? layerNames[i] : $"cell_{i:D2}";
                SourceIntakeAnalyzer.SavePng(cells[i], Path.Combine(outputDir, $"_cell_{layerName}.png"));
                using SKBitmap aligned = Live2DBatchSplitToolkit.WarpPremulWithAffine(cells[i], reference.Width, reference.Height, resolvedAff);

                string outPath = Path.Combine(outputDir, $"{layerName}.png");
                if (cropBox is { } cb && fullSize is { } fs)
                {
                    using SKBitmap fullImg = Live2DBatchSplitToolkit.PasteCropBackToFullCanvas(aligned, cb, fs);
                    SourceIntakeAnalyzer.SavePng(fullImg, outPath);
                }
                else
                {
                    SourceIntakeAnalyzer.SavePng(aligned, outPath);
                }

                Console.WriteLine($"[{layerName}] Joint-Warped -> {outPath}");
                cells[i].Dispose();
            }

            return;
        }

        // Pass 1: try direct SIFT/ORB registration on all cells and record best high-inlier affine
        SKBitmap?[] alignedCells = new SKBitmap?[cells.Length];
        FeatureRegistrationResult[] regResults = new FeatureRegistrationResult[cells.Length];
        double[]?[] affines = new double[]?[cells.Length];
        double[]? bestSiblingAffine = null;
        int bestInliers = 0;

        for (int i = 0; i < cells.Length; i++)
        {
            string layerName = i < layerNames.Length ? layerNames[i] : $"cell_{i:D2}";
            SourceIntakeAnalyzer.SavePng(cells[i], Path.Combine(outputDir, $"_cell_{layerName}.png"));

            alignedCells[i] = Live2DBatchSplitToolkit.RegisterQuadrantToReference(
                reference,
                cells[i],
                out FeatureRegistrationResult reg,
                out double[]? aff);
            regResults[i] = reg;
            affines[i] = aff;
            if (reg.Applied && aff is not null && reg.InlierCount > bestInliers)
            {
                bestInliers = reg.InlierCount;
                bestSiblingAffine = aff;
            }
        }

        // Pass 2: for tiny low-feature parts (brows, mouth, sclera, lashes), borrow best sibling affine
        for (int i = 0; i < cells.Length; i++)
        {
            string layerName = i < layerNames.Length ? layerNames[i] : $"cell_{i:D2}";
            if (!regResults[i].Applied && bestSiblingAffine is not null)
            {
                alignedCells[i]?.Dispose();
                alignedCells[i] = Live2DBatchSplitToolkit.RegisterQuadrantToReference(
                    reference,
                    cells[i],
                    out FeatureRegistrationResult retryReg,
                    out _,
                    fallbackAffine2x3: bestSiblingAffine);
                regResults[i] = retryReg;
            }

            string outPath = Path.Combine(outputDir, $"{layerName}.png");
            using SKBitmap aligned = alignedCells[i]!;
            if (cropBox is { } cb && fullSize is { } fs)
            {
                using SKBitmap fullImg = Live2DBatchSplitToolkit.PasteCropBackToFullCanvas(aligned, cb, fs);
                SourceIntakeAnalyzer.SavePng(fullImg, outPath);
            }
            else
            {
                SourceIntakeAnalyzer.SavePng(aligned, outPath);
            }

            FeatureRegistrationResult r = regResults[i];
            Console.WriteLine($"[{layerName}] Applied={r.Applied} Inliers={r.InlierCount} Scale={r.EstimatedScale:F3} Shift=({r.ShiftX:F1},{r.ShiftY:F1}) -> {outPath}");
            if (!r.Applied || r.InlierCount < 8)
            {
                Console.WriteLine($"  Note: {r.Notes}");
            }

            cells[i].Dispose();
        }
    }

    /// <summary>
    /// Deterministically polishes and assembles P1/P2/P3/P4 4-pass outputs into a clean, Z-ordered
    /// raw_layers/ folder ready for egobone verify -> rig -> pack -> Live2D/Spine export.
    /// </summary>
    [Command("assemble-4pass")]
    public void Assemble4Pass(
        [Argument] string taskDir,
        string headCropBox)
    {
        int[] cb = [.. headCropBox.Split(',').Select(int.Parse)];
        PixelBbox headBox = new(cb[0], cb[1], cb[2], cb[3]);

        string p1Dir = Path.Combine(taskDir, "p1_layers");
        string p2Dir = Path.Combine(taskDir, "p2_layers");
        string p3Dir = Path.Combine(taskDir, "p3_layers");
        string p4Dir = Path.Combine(taskDir, "p4_layers");
        string rawDir = Path.Combine(taskDir, "raw_layers");
        if (Directory.Exists(rawDir))
        {
            foreach (string old in Directory.GetFiles(rawDir, "*.png")) File.Delete(old);
        }
        Directory.CreateDirectory(rawDir);

        using SKBitmap wholeHead = SourceIntakeAnalyzer.DecodeAsRgba8888(Path.Combine(p1Dir, "04_whole_head.png"));

        // 1. Back hair + tail (from P1): trim any stray top ahoge / outer crown spikes & side-bun silhouettes
        // above the forehead that belong to bangs/cat_ears/side_hair so head turns NEVER expose a double ahoge or double buns!
        using SKBitmap backHairBmp = SourceIntakeAnalyzer.DecodeAsRgba8888(Path.Combine(p1Dir, "01_back_hair_tail.png"));
        using SKBitmap faceGuidePre = SourceIntakeAnalyzer.DecodeAsRgba8888(Path.Combine(p2Dir, "04_face_base.png"));
        Live2DBatchSplitToolkit.MaskLayerToGuideSilhouette(faceGuidePre, wholeHead, dilatePx: 2, featherPx: 2);
        TrimDuplicateCrownFromBackHair(backHairBmp, faceGuidePre);
        SourceIntakeAnalyzer.SavePng(backHairBmp, Path.Combine(rawDir, "01_back_hair_tail.png"));

        // 2. Body inner with extended neck (from P1)
        File.Copy(Path.Combine(p1Dir, "02_body_inner.png"), Path.Combine(rawDir, "02_body_inner.png"), overwrite: true);

        // 3. Split arms into arm_r (viewer-left, placed above hair_side_r!) & arm_l (viewer-right)
        using SKBitmap armsPair = SourceIntakeAnalyzer.DecodeAsRgba8888(Path.Combine(p1Dir, "03_arms_sleeves.png"));
        (SKBitmap armR, SKBitmap armL, int armSplitX) = Live2DBatchSplitToolkit.SplitLeftRightAtEmptiestColumn(armsPair);
        using (armR)
        using (armL)
        {
            SourceIntakeAnalyzer.SavePng(armL, Path.Combine(rawDir, "03_arm_l.png"));
            SourceIntakeAnalyzer.SavePng(armR, Path.Combine(rawDir, "18_arm_r.png"));
        }

        // 4. Face base masked cleanly to whole_head chin contour (removes pink neck stub cleanly)
        using SKBitmap faceBase = SourceIntakeAnalyzer.DecodeAsRgba8888(Path.Combine(p2Dir, "04_face_base.png"));
        Live2DBatchSplitToolkit.MaskLayerToGuideSilhouette(faceBase, wholeHead, dilatePx: 2, featherPx: 2);
        SourceIntakeAnalyzer.SavePng(faceBase, Path.Combine(rawDir, "04_face_base.png"));

        // 5. Nose & mouth
        File.Copy(Path.Combine(p2Dir, "05_nose_mouth.png"), Path.Combine(rawDir, "05_nose_mouth.png"), overwrite: true);

        // Find shared exact center split column from P2 eyes pair
        using SKBitmap eyesPairRef = SourceIntakeAnalyzer.DecodeAsRgba8888(Path.Combine(p2Dir, "06_eyes_pair.png"));
        (SKBitmap tmpER, SKBitmap tmpEL, int eyeSplitX) = Live2DBatchSplitToolkit.SplitLeftRightAtEmptiestColumn(eyesPairRef);
        tmpER.Dispose();
        tmpEL.Dispose();

        // 6-13. P4 eyes (sclera, iris, lashes_upper with duplicate brows trimmed, closed blink) split via shared eyeSplitX
        using SKBitmap scleraPair = SourceIntakeAnalyzer.DecodeAsRgba8888(Path.Combine(p4Dir, "01_eye_sclera_pair.png"));
        using SKBitmap irisPair = SourceIntakeAnalyzer.DecodeAsRgba8888(Path.Combine(p4Dir, "02_eye_iris_pair.png"));
        using SKBitmap lashesPair = SourceIntakeAnalyzer.DecodeAsRgba8888(Path.Combine(p4Dir, "03_eye_lashes_upper_pair.png"));
        using SKBitmap closedPair = SourceIntakeAnalyzer.DecodeAsRgba8888(Path.Combine(p4Dir, "04_eye_closed_blink_pair.png"));
        using SKBitmap browPair = SourceIntakeAnalyzer.DecodeAsRgba8888(Path.Combine(p2Dir, "11_brow_pair.png"));

        Live2DBatchSplitToolkit.TrimAboveEyeLashesUsingSclera(lashesPair, scleraPair, creaseAllowanceRatio: 0.62f);

        void SaveSplit(SKBitmap pair, string fileR, string fileL)
        {
            (SKBitmap rImg, SKBitmap lImg, _) = Live2DBatchSplitToolkit.SplitLeftRightAtEmptiestColumn(pair, eyeSplitX);
            using (rImg)
            using (lImg)
            {
                SourceIntakeAnalyzer.SavePng(rImg, Path.Combine(rawDir, fileR));
                SourceIntakeAnalyzer.SavePng(lImg, Path.Combine(rawDir, fileL));
            }
        }

        SaveSplit(scleraPair, "06_eye_r_sclera.png", "08_eye_l_sclera.png");
        SaveSplit(irisPair, "07_eye_r_iris.png", "09_eye_l_iris.png");
        SaveSplit(lashesPair, "10_eye_r_lashes_upper.png", "11_eye_l_lashes_upper.png");
        SaveSplit(closedPair, "12_eye_r_closed.png", "13_eye_l_closed.png");
        SaveSplit(browPair, "14_brow_r.png", "15_brow_l.png");

        // 16-17. Side hair R & L: mask cleanly to dilated whole_head silhouette so crop-edge rear hair disappears,
        // remove any stray blue nape tab intruding onto clearly visible lower face skin, then extend below-crop side locks!
        using SKBitmap sideR = SourceIntakeAnalyzer.DecodeAsRgba8888(Path.Combine(p3Dir, "12_hair_side_R.png"));
        using SKBitmap sideL = SourceIntakeAnalyzer.DecodeAsRgba8888(Path.Combine(p3Dir, "13_hair_side_L.png"));
        Live2DBatchSplitToolkit.MaskLayerToGuideSilhouette(sideR, wholeHead, dilatePx: 8, featherPx: 3);
        Live2DBatchSplitToolkit.MaskLayerToGuideSilhouette(sideL, wholeHead, dilatePx: 8, featherPx: 3);
        string cleanSrcPath = Path.Combine(taskDir, "00_source_clean.png");
        if (File.Exists(cleanSrcPath))
        {
            using SKBitmap cleanSrc = SourceIntakeAnalyzer.DecodeAsRgba8888(cleanSrcPath);
            EraseHairIntrudingOnVisibleChin(sideR, cleanSrc, faceBase);
            EraseHairIntrudingOnVisibleChin(sideL, cleanSrc, faceBase);
        }
        Live2DBatchSplitToolkit.ContinueLongSideHairBelowHeadCrop(wholeHead, sideR, sideL, headBox);
        SourceIntakeAnalyzer.SavePng(sideR, Path.Combine(rawDir, "16_hair_side_r.png"));
        SourceIntakeAnalyzer.SavePng(sideL, Path.Combine(rawDir, "17_hair_side_l.png"));

        // 19-20. Front bangs + ahoge & cat ears + star hairclips
        File.Copy(Path.Combine(p3Dir, "14_hair_bangs.png"), Path.Combine(rawDir, "19_hair_bangs.png"), overwrite: true);
        File.Copy(Path.Combine(p3Dir, "15_headwear_cat_ears.png"), Path.Combine(rawDir, "20_headwear_cat_ears.png"), overwrite: true);

        // Run rear-hair behind-face audit on final assembled layers
        using SKBitmap finalBack = SourceIntakeAnalyzer.DecodeAsRgba8888(Path.Combine(rawDir, "01_back_hair_tail.png"));
        RearHairAuditResult audit = Live2DBatchSplitToolkit.AuditAndRepairRearHairCoverage(finalBack, faceBase);
        Console.WriteLine($"Assembled 20 Live2D layers into '{rawDir}' (armSplitX={armSplitX}, eyeSplitX={eyeSplitX}).");
        Console.WriteLine($"Rear-Hair Audit [{(audit.Passed ? "PASS" : "REPAIR")}]: {audit.Guidance}");
    }

    private static void TrimDuplicateCrownFromBackHair(SKBitmap backHair, SKBitmap faceBase)
    {
        int w = backHair.Width;
        int h = backHair.Height;
        PixelBbox face = SourceIntakeAnalyzer.ComputeSilhouetteMetrics(faceBase, out _, out _);
        if (face.IsEmpty)
        {
            return;
        }

        // Only trim the protruding top ahoge and outer side-bun horns strictly above temple level
        // (y < face.Y + 0.28 * face.Height) with a smooth vertical fade so flowing shoulder hair never notches!
        float cx = face.Center.X;
        float topCrownY = face.Y - (face.Height * 0.08f);
        float cutY = face.Y + (face.Height * 0.26f);
        float fadeEndY = face.Y + (face.Height * 0.42f);
        float crownRx = face.Width * 0.66f;
        float crownRy = System.Math.Max(1f, fadeEndY - topCrownY);

        Span<byte> px = SourceIntakeAnalyzer.GetPixelSpan(backHair);
        int maxY = System.Math.Min(h, (int)MathF.Ceiling(fadeEndY));
        for (int y = 0; y < maxY; y++)
        {
            // Vertical mask: 1.0 above cutY, smoothly fading to 0.0 at fadeEndY so there is NEVER a horizontal line
            float vWeight = y <= cutY ? 1f : 1f - ((y - cutY) / System.Math.Max(1f, fadeEndY - cutY));
            float ny = (y - fadeEndY) / crownRy;
            int rowBase = y * w;
            for (int x = 0; x < w; x++)
            {
                int idx = (rowBase + x) * 4;
                byte a = px[idx + 3];
                if (a == 0) continue;

                float nx = (x - cx) / MathF.Max(1f, crownRx);
                float r = MathF.Sqrt((nx * nx) + (ny * ny));
                if (r > 0.90f)
                {
                    float radialTrim = System.Math.Clamp((r - 0.90f) / 0.14f, 0f, 1f);
                    float keep = 1f - (radialTrim * vWeight);
                    if (keep <= 0.02f)
                    {
                        px[idx] = px[idx + 1] = px[idx + 2] = px[idx + 3] = 0;
                    }
                    else
                    {
                        px[idx + 3] = (byte)System.Math.Clamp((int)MathF.Round(a * keep), 0, 255);
                    }
                }
            }
        }
    }

    private static void EraseHairIntrudingOnVisibleChin(SKBitmap sideHair, SKBitmap cleanSource, SKBitmap faceBase)
    {
        int w = sideHair.Width;
        int h = sideHair.Height;
        if (cleanSource.Width != w || cleanSource.Height != h || faceBase.Width != w || faceBase.Height != h)
        {
            return;
        }

        PixelBbox faceBounds = SourceIntakeAnalyzer.ComputeSilhouetteMetrics(faceBase, out _, out _);
        if (faceBounds.IsEmpty)
        {
            return;
        }

        int lowerFaceStartY = faceBounds.Y + (int)(faceBounds.Height * 0.55f);
        int lowerFaceEndY = System.Math.Min(h, faceBounds.Bottom + 18);
        int x0 = System.Math.Max(0, faceBounds.X - 10);
        int x1 = System.Math.Min(w, faceBounds.Right + 10);

        Span<byte> hairPx = SourceIntakeAnalyzer.GetPixelSpan(sideHair);
        ReadOnlySpan<byte> srcPx = SourceIntakeAnalyzer.GetPixelSpan(cleanSource);
        ReadOnlySpan<byte> facePx = SourceIntakeAnalyzer.GetPixelSpan(faceBase);

        for (int y = lowerFaceStartY; y < lowerFaceEndY; y++)
        {
            int rowBase = y * w;
            for (int x = x0; x < x1; x++)
            {
                int idx = (rowBase + x) * 4;
                if (hairPx[idx + 3] <= 8) continue;

                // If the original source pixel here is warm visible skin/chin OR transparent neck edge while faceBase is opaque,
                // erase stray cool-toned nape tab mistakenly painted onto side hair.
                bool coolHairPixel = hairPx[idx + 2] >= hairPx[idx] - 8;
                bool srcIsWarmSkin = srcPx[idx + 3] >= 180 && srcPx[idx] >= 175 && (srcPx[idx] - srcPx[idx + 2]) >= 14;
                bool insideChin = facePx[idx + 3] >= 120;
                if (coolHairPixel && (srcIsWarmSkin || (insideChin && srcPx[idx] > srcPx[idx + 2] + 6)))
                {
                    hairPx[idx] = hairPx[idx + 1] = hairPx[idx + 2] = hairPx[idx + 3] = 0;
                }
            }
        }
    }

    /// <summary>
    /// Extends long side hair cut off at the bottom of the P2/P3 head crop by splicing below-crop P1 whole-head locks
    /// underneath hair_side_R and hair_side_L with a 3% vertical overlap.
    /// </summary>
    [Command("continue-side-hair")]
    public void ContinueSideHair(
        [Argument] string p1WholeHeadPng,
        [Argument] string hairSideRPng,
        [Argument] string hairSideLPng,
        string cropBox)
    {
        int[] cb = [.. cropBox.Split(',').Select(int.Parse)];
        PixelBbox box = new(cb[0], cb[1], cb[2], cb[3]);
        using SKBitmap head = SourceIntakeAnalyzer.DecodeAsRgba8888(p1WholeHeadPng);
        using SKBitmap sideR = SourceIntakeAnalyzer.DecodeAsRgba8888(hairSideRPng);
        using SKBitmap sideL = SourceIntakeAnalyzer.DecodeAsRgba8888(hairSideLPng);
        Live2DBatchSplitToolkit.ContinueLongSideHairBelowHeadCrop(head, sideR, sideL, box);
        SourceIntakeAnalyzer.SavePng(sideR, hairSideRPng);
        SourceIntakeAnalyzer.SavePng(sideL, hairSideLPng);
        Console.WriteLine($"Continued long side hair below crop y={box.Bottom} into '{hairSideRPng}' and '{hairSideLPng}'.");
    }

    /// <summary>
    /// Composites an ordered list of transparent PNG layers onto a clean side-by-side comparison PNG (Original | Restacked).
    /// </summary>
    [Command("compose-compare")]
    public void ComposeCompare(
        [Argument] string referenceImage,
        [Argument] string layerDir,
        [Argument] string outputPng,
        string? order = null)
    {
        using SKBitmap refUnpremul = SourceIntakeAnalyzer.DecodeAsRgba8888(referenceImage);
        using SKBitmap refPremul = SourceIntakeAnalyzer.ConvertToRgba8888Premul(refUnpremul);
        int w = refPremul.Width;
        int h = refPremul.Height;

        string[] files = !string.IsNullOrWhiteSpace(order)
            ? [.. order.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(f => Path.Combine(layerDir, f.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? f : $"{f}.png"))]
            : [.. Directory.GetFiles(layerDir, "*.png").Where(f => !Path.GetFileName(f).StartsWith("_", StringComparison.Ordinal)).OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)];

        using SKBitmap canvas = new(new SKImageInfo(w * 2, h, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (SKCanvas c = new(canvas))
        {
            c.Clear(new SKColor(28, 30, 42, 255));
            c.DrawBitmap(refPremul, 0, 0);

            foreach (string file in files)
            {
                if (!File.Exists(file)) continue;
                using SKBitmap layer = SourceIntakeAnalyzer.DecodeAsRgba8888(file);
                using SKBitmap layerPremul = SourceIntakeAnalyzer.ConvertToRgba8888Premul(layer);
                c.DrawBitmap(layerPremul, w, 0);
            }
        }

        using SKBitmap outUnpremul = SourceIntakeAnalyzer.ConvertToRgba8888Unpremul(canvas);
        SourceIntakeAnalyzer.SavePng(outUnpremul, outputPng);
        Console.WriteLine($"Saved side-by-side comparison ({files.Length} layers) to '{Path.GetFullPath(outputPng)}'");
    }

    /// <summary>
    /// Audits rear hair coverage behind face_base (eroded 5%) to detect transparency holes before head turns; optionally composites a P3 shadowed rear insert behind missing holes.
    /// </summary>
    [Command("check-rear-hair")]
    public void CheckRearHair(
        [Argument] string backHairPng,
        [Argument] string faceBasePng,
        string? underlayInsertPng = null,
        string? outRepairedPng = null,
        bool json = false)
    {
        using SKBitmap back = SourceIntakeAnalyzer.DecodeAsRgba8888(backHairPng);
        using SKBitmap face = SourceIntakeAnalyzer.DecodeAsRgba8888(faceBasePng);
        using SKBitmap? insert = !string.IsNullOrWhiteSpace(underlayInsertPng) && File.Exists(underlayInsertPng)
            ? SourceIntakeAnalyzer.DecodeAsRgba8888(underlayInsertPng)
            : null;

        RearHairAuditResult audit = Live2DBatchSplitToolkit.AuditAndRepairRearHairCoverage(back, face, insert);
        if (!string.IsNullOrWhiteSpace(outRepairedPng) && audit.UsedUnderlayInsert)
        {
            SourceIntakeAnalyzer.SavePng(back, outRepairedPng);
        }

        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(audit, EgoJsonContext.Default.RearHairAuditResult));
        }
        else
        {
            Console.WriteLine($"Rear-Hair Audit [{(audit.Passed ? "PASS" : "REPAIR")}] — Coverage: {audit.CoveragePercent:F2}% ({audit.MissingRearPixelsAfter} missing px)");
            Console.WriteLine($"  {audit.Guidance}");
        }
    }

    /// <summary>
    /// Imports a pre-layered .psd directly into raw_layers/ and 00_source_clean.png without needing image generation.
    /// </summary>
    [Command("import-psd")]
    public void ImportPsd(
        [Argument] string psdPath,
        string workspace = "./workspace",
        string? taskId = null,
        bool json = false)
    {
        TaskPlanManifest manifest = RigPipelineService.ImportPsdTask(psdPath, workspace, taskId);
        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(manifest, EgoJsonContext.Default.TaskPlanManifest));
        }
        else
        {
            Console.WriteLine($"Imported PSD into task '{manifest.TaskId}' ({manifest.TaskDirectory})");
            Console.WriteLine($"  Framing: {manifest.Framing} | Next: {manifest.NextAction}");
        }
    }

    /// <summary>
    /// Normalizes resolution/alpha, aligns layers via OpenCV ECC, grafts original pixels, and computes SSIM + bbox fault diagnostics.
    /// </summary>
    [Command("verify")]
    public void Verify(
        [Argument] string taskDir,
        float ssimThreshold = 0.96f,
        bool disableEcc = false,
        bool json = false)
    {
        QaVerificationReport report = RigPipelineService.VerifyLayers(taskDir, ssimThreshold, enableEccAlignment: !disableEcc);
        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(report, EgoJsonContext.Default.QaVerificationReport));
        }
        else
        {
            Console.WriteLine($"QA Verification [{(report.Passed ? "PASS" : "FAIL")}] — Overall SSIM: {report.OverallSsim:F4} (threshold {report.SsimThreshold:F2})");
            Console.WriteLine($"  Layers: {report.LayersProcessed} | ECC Aligned: {report.LayersAlignedWithEcc} | Heatmap: {report.HeatmapPath}");
            foreach (FailedLayerDiagnostic fail in report.FailedLayers)
            {
                Console.WriteLine($"  [!] {fail.LayerFile} ({fail.IssueCode}): {fail.FixPromptHint}");
            }
        }
    }

    /// <summary>
    /// Builds triangulated meshes (with BottomEdgePinned flags), framing-aware skeleton, 25-pose head grid, XPBD springs, and parameters.
    /// Pass --single-mesh for zero-seam continuous multi-bone smooth skinning directly from 00_source_clean.png.
    /// </summary>
    [Command("rig")]
    public void Rig(
        [Argument] string taskDir,
        string? name = null,
        bool singleMesh = false,
        bool json = false)
    {
        RigOperationResult result = singleMesh
            ? RigPipelineService.BuildSingleMeshSkinnedRig(taskDir, name)
            : RigPipelineService.BuildRig(taskDir, name);
        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(result, EgoJsonContext.Default.RigOperationResult));
        }
        else
        {
            Console.WriteLine(result.Message);
            Console.WriteLine($"  Checkpoint: {result.CheckpointId} | Document: {result.OutputPath}");
        }
    }

    /// <summary>
    /// Restores document.json from a previously recorded transactional checkpoint (cp_XXX).
    /// </summary>
    [Command("restore")]
    public void Restore(
        [Argument] string taskDir,
        [Argument] string checkpointId,
        bool json = false)
    {
        RigOperationResult result = RigPipelineService.RestoreCheckpoint(taskDir, checkpointId);
        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(result, EgoJsonContext.Default.RigOperationResult));
        }
        else
        {
            Console.WriteLine(result.Message);
        }
    }

    /// <summary>
    /// Compiles a task rig + MaxRects atlas into a single-file .ebone (EGOB) Little-Endian container.
    /// </summary>
    [Command("pack")]
    public void Pack(
        [Argument] string taskDir,
        string output,
        string format = "webp",
        bool json = false)
    {
        RigOperationResult result = RigPipelineService.PackEbone(taskDir, output, format);
        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(result, EgoJsonContext.Default.RigOperationResult));
        }
        else
        {
            Console.WriteLine(result.Message);
        }
    }

    /// <summary>
    /// Exports a rigged task to Spine 3.8, 4.1, 4.2, or 4.3 JSON + .atlas + PNG atlas.
    /// </summary>
    [Command("export spine")]
    public void ExportSpine(
        [Argument] string taskDir,
        string output,
        string version = "4.3",
        bool json = false)
    {
        SpineDialect dialect = SpineDialectExtensions.ParseDialect(version);
        SpineExportResult result = SpineJsonExporter.ExportTaskDirectory(taskDir, dialect, output);
        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(result, CliJsonContext.Default.SpineExportResult));
        }
        else
        {
            Console.WriteLine($"Exported Spine {dialect.ToVersionString()} to '{output}'");
            Console.WriteLine($"  JSON: {result.JsonPath} | Atlas: {result.AtlasPath} | Physics: {result.PhysicsConstraintCount}");
        }
    }

    /// <summary>
    /// Exports a rigged task into a Big-Endian layered .psd with Live2D Cubism lsct folder hierarchies.
    /// </summary>
    [Command("export psd")]
    public void ExportPsd(
        [Argument] string taskDir,
        string output,
        bool json = false)
    {
        int layerCount = Live2DPsdWriter.ExportTaskToPsd(taskDir, output);
        PsdExportCliResult result = new(true, Path.GetFullPath(output), layerCount);
        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(result, CliJsonContext.Default.PsdExportCliResult));
        }
        else
        {
            Console.WriteLine($"Exported {layerCount} grouped layers to Live2D PSD '{result.OutputPsdPath}'");
        }
    }

    /// <summary>
    /// Runs a deterministic 9x9 pose-grid triangle orientation and stretch distortion audit on a rigged task.
    /// </summary>
    [Command("audit-mesh")]
    public void AuditMesh([Argument] string taskDir, bool json = false)
    {
        MeshQualityAuditReport report = RigPipelineService.AuditMeshQuality(taskDir);
        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(report, EgoJsonContext.Default.MeshQualityAuditReport));
        }
        else
        {
            Console.WriteLine($"9x9 Mesh Audit [{(report.Passed ? "PASS" : "WARN")}] — Poses: {report.PosesEvaluated} | Meshes: {report.MeshesEvaluated} | Inverted: {report.InvertedTriangleCount} | MaxStretch: {report.MaxStretchRatio:F2}x");
            foreach (string finding in report.Findings) Console.WriteLine($"  - {finding}");
        }
    }

    /// <summary>
    /// Pass 5 (One-Click Expression &amp; Sticker Kit): slices a 2x2 #00FF00 head-crop grid into
    /// 21_blush_overlay, 22_mouth_alt, 23_eye_fx_overlay, and 24_emote_fx and optionally rebuilds the rig.
    /// </summary>
    [Command("assemble-expressions")]
    public void AssembleExpressions(
        [Argument] string taskDir,
        string sheet,
        string? cropBox = null,
        int trim = 8,
        bool rebuildRig = true,
        bool json = false)
    {
        PixelBbox? explicitBox = null;
        if (!string.IsNullOrWhiteSpace(cropBox))
        {
            int[] cb = [.. cropBox.Split(',').Select(int.Parse)];
            explicitBox = new PixelBbox(cb[0], cb[1], cb[2], cb[3]);
        }

        ExpressionKitAssemblyResult result = Live2DBatchSplitToolkit.AssembleExpressionKitFromSheet(
            taskDir,
            sheet,
            explicitBox,
            trim);

        if (rebuildRig && result.Success && File.Exists(Path.Combine(taskDir, "document.json")))
        {
            EgoDocument existing = RigPipelineService.LoadDocument(taskDir);
            RigPipelineService.BuildRig(taskDir, existing.Name);
        }

        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(result, EgoJsonContext.Default.ExpressionKitAssemblyResult));
        }
        else
        {
            Console.WriteLine(result.Guidance);
        }
    }

    /// <summary>
    /// Pass 6 (One-Click Outfit Swap): slices a 2x2 #00FF00 outfit grid (torso, arms pair, headwear, optional back acc),
    /// aligns parts to the Live2D skeleton, packs an incremental .eskin package, and optionally embeds it in document.json.
    /// </summary>
    [Command("assemble-outfit")]
    public void AssembleOutfit(
        [Argument] string taskDir,
        string sheet,
        string skinId,
        string skinName,
        string? output = null,
        string format = "webp",
        int trim = 8,
        bool rebuildRig = true,
        bool json = false)
    {
        OutfitSwapAssemblyResult result = Live2DBatchSplitToolkit.AssembleOutfitSwapFromSheet(
            taskDir,
            sheet,
            skinId,
            skinName,
            output,
            format,
            trim);

        if (rebuildRig && result.Success && File.Exists(Path.Combine(taskDir, "document.json")))
        {
            EgoDocument existing = RigPipelineService.LoadDocument(taskDir);
            RigPipelineService.BuildRig(taskDir, existing.Name);
        }

        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(result, EgoJsonContext.Default.OutfitSwapAssemblyResult));
        }
        else
        {
            Console.WriteLine(result.Guidance);
        }
    }

    /// <summary>
    /// Packs an incremental hot-mountable .eskin (ESKN) outfit package from replacement slot PNG layers.
    /// </summary>
    [Command("pack-skin")]
    public void PackSkin(
        [Argument] string taskDir,
        string skinId,
        string skinName,
        string layersDir,
        string output,
        string format = "webp",
        bool json = false)
    {
        RigOperationResult result = RigPipelineService.PackSkinPackage(taskDir, skinId, skinName, layersDir, output, format);
        if (json) Console.WriteLine(JsonSerializer.Serialize(result, EgoJsonContext.Default.RigOperationResult));
        else Console.WriteLine(result.Message);
    }

    /// <summary>
    /// Exports a task's animations into a portable cross-character .eanim (EANI) package.
    /// </summary>
    [Command("pack-anim")]
    public void PackAnim([Argument] string taskDir, string output, bool json = false)
    {
        RigOperationResult result = RigPipelineService.PackAnimationPackage(taskDir, output);
        if (json) Console.WriteLine(JsonSerializer.Serialize(result, EgoJsonContext.Default.RigOperationResult));
        else Console.WriteLine(result.Message);
    }

    /// <summary>
    /// Retargets and imports a portable .eanim (EANI) package into a task's document.json (with checkpoint).
    /// </summary>
    [Command("import-anim")]
    public void ImportAnim([Argument] string taskDir, [Argument] string eanimFile, bool json = false)
    {
        RigOperationResult result = RigPipelineService.ImportAnimationPackage(taskDir, eanimFile);
        if (json) Console.WriteLine(JsonSerializer.Serialize(result, EgoJsonContext.Default.RigOperationResult));
        else Console.WriteLine(result.Message);
    }

    /// <summary>
    /// Inspects a compiled .ebone (EGOB) binary container and validates its CRC32 checksums.
    /// </summary>
    [Command("inspect")]
    public void Inspect([Argument] string eboneFile, bool json = false)
    {
        EboneInspectResult info = RigPipelineService.InspectEbone(eboneFile);
        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(info, EgoJsonContext.Default.EboneInspectResult));
        }
        else
        {
            Console.WriteLine($"EgoBone Container '{info.Name}' (v{info.ContainerVersion}, CRC={(info.ChecksumValid ? "OK" : "INVALID")})");
            Console.WriteLine($"  Canvas: {info.Canvas.Width}x{info.Canvas.Height} | Framing: {info.Framing} | Atlas: {info.AtlasFormat} ({info.AtlasChunkBytes} bytes)");
            Console.WriteLine($"  Bones: {info.BoneCount} | Slots: {info.SlotCount} | Meshes: {info.MeshCount} | Params: {info.ParameterCount} | Springs: {info.SpringCount}");
        }
    }
}
