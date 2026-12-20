using System.Numerics.Tensors;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using EgoBone.Core.Math;
using EgoBone.Core.Models;
using SkiaSharp;

namespace EgoBone.Core.Intake;

/// <summary>
/// Options overriding automatic optional-layer pruning during Step-0 intake analysis.
/// </summary>
public sealed class SourceIntakeOptions
{
    public HashSet<string> IncludeOptionalLayers { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> ExcludeOptionalLayers { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public CharacterFramingMode? OverrideFraming { get; init; }
}

/// <summary>
/// Step-0 deterministic intake analyzer:
/// 1. Background and matte triage (native RGBA sanitize, uniform studio flood-fill + color unmultiplication, or scenic Stage-0 cutout job).
/// 2. PNG tEXt/iTXt/zTXt tag sniffing to dynamically prune optional layers.
/// 3. Framing and silhouette classification (FullBody / CowboyShot / UpperBodyBust) + adaptive root origin.
/// </summary>
public static class SourceIntakeAnalyzer
{
    private static readonly (string LayerId, string FolderGroup, int ZOrder, string[] Keywords)[] OptionalLayerSpecs =
    [
        ("tail", "Accessories", 5, ["tail", "cat tail", "fox tail", "wolf tail", "dragon tail", "demon tail", "bunny tail"]),
        ("wings", "Accessories", 4, ["wings", "angel wings", "demon wings", "bat wings", "fairy wings", "feathered wings"]),
        ("cape", "Body", 6, ["cape", "cloak", "mantle", "capelet"]),
        ("ahoge", "Hair", 86, ["ahoge", "antenna hair", "cowlick"]),
        ("headwear", "Accessories", 90, ["hat", "witch hat", "beret", "crown", "tiara", "ribbon", "headband", "hair ornament", "hairpin", "cat ears", "animal ears", "horns", "halo"]),
        ("apron", "Body", 35, ["apron", "maid apron", "waist apron"]),
        ("held_prop", "Accessories", 92, ["holding", "sword", "staff", "wand", "book", "umbrella", "parasol", "microphone", "guitar", "cup", "teacup", "weapon", "bouquet", "fan"])
    ];

    public static TaskPlanManifest AnalyzeAndPlan(
        string sourceImagePath,
        string workspaceRoot,
        string? taskId = null,
        SourceIntakeOptions? options = null)
    {
        if (!File.Exists(sourceImagePath))
        {
            throw new FileNotFoundException($"Source character image not found: {sourceImagePath}", sourceImagePath);
        }

        options ??= new SourceIntakeOptions();
        string resolvedTaskId = string.IsNullOrWhiteSpace(taskId)
            ? $"{SanitizeId(Path.GetFileNameWithoutExtension(sourceImagePath))}_{DateTimeOffset.UtcNow:yyyyMMdd_HHmmss}"
            : SanitizeId(taskId);

        string taskDir = Path.Combine(workspaceRoot, "tasks", resolvedTaskId);
        Directory.CreateDirectory(taskDir);
        Directory.CreateDirectory(Path.Combine(taskDir, "raw_layers"));
        Directory.CreateDirectory(Path.Combine(taskDir, "verified_layers"));
        Directory.CreateDirectory(Path.Combine(taskDir, "checkpoints"));
        Directory.CreateDirectory(Path.Combine(taskDir, "exports"));

        PngPromptMetadata promptMeta = PngMetadataSniffer.SniffFile(sourceImagePath);

        using SKBitmap decoded = DecodeAsRgba8888(sourceImagePath);
        CanvasSize canvas = new(decoded.Width, decoded.Height);

        BackgroundType bgType = ClassifyBackground(decoded, out byte bgR, out byte bgG, out byte bgB);

        string? cleanSourcePath = null;
        PixelBbox opaqueBounds;
        float? ankleMidX = null;
        float? torsoCenterX = null;

        if (bgType == BackgroundType.NativeTransparent)
        {
            SanitizeEdgeAlphaNoise(decoded);
            cleanSourcePath = Path.Combine(taskDir, "00_source_clean.png");
            SavePng(decoded, cleanSourcePath);
            opaqueBounds = ComputeSilhouetteMetrics(decoded, out ankleMidX, out torsoCenterX);
        }
        else if (bgType == BackgroundType.SolidStudioMatte)
        {
            StripSolidBackgroundWithUnmultiply(decoded, bgR, bgG, bgB);
            cleanSourcePath = Path.Combine(taskDir, "00_source_clean.png");
            SavePng(decoded, cleanSourcePath);
            opaqueBounds = ComputeSilhouetteMetrics(decoded, out ankleMidX, out torsoCenterX);
        }
        else
        {
            // Complex scenic background: do NOT guess with crude thresholding.
            opaqueBounds = new PixelBbox(0, 0, decoded.Width, decoded.Height);
            torsoCenterX = decoded.Width * 0.5f;
        }

        CharacterFramingMode framing = options.OverrideFraming
            ?? ClassifyFraming(canvas, opaqueBounds, bgType, promptMeta);

        Vec2 rootOrigin = CoordinateSpace.ComputeAdaptiveRootOrigin(
            canvas,
            framing,
            opaqueBounds,
            ankleMidX,
            torsoCenterX);

        (List<LayerDecompositionJob> jobs, List<string> prunedOptional) = BuildLayerJobs(
            canvas,
            bgType,
            framing,
            promptMeta,
            options);

        string handoffPath = Path.Combine(taskDir, "HANDOFF_PROMPT.md");
        string nextAction = bgType == BackgroundType.ComplexScenic
            ? "Run Stage-0 cutout job (00_source_cutout.png) via external image-capable model/ComfyUI, then generate rounds 1-4 (max 3 concurrent layers) and call egobone_verify_layers."
            : "Generate rounds 1-4 transparent PNG layers into raw_layers/ (max 3 concurrent layers aligned to 00_source_clean.png), then call egobone_verify_layers.";

        TaskPlanManifest manifest = new()
        {
            TaskId = resolvedTaskId,
            TaskDirectory = taskDir,
            SourceImagePath = Path.GetFullPath(sourceImagePath),
            CleanSourcePath = cleanSourcePath,
            Canvas = canvas,
            Background = bgType,
            Framing = framing,
            OpaqueBounds = opaqueBounds,
            RootOriginImagePx = rootOrigin,
            PromptMetadata = promptMeta,
            MaxConcurrentJobs = 3,
            RequiredCapability = "image_generation",
            Jobs = jobs,
            PrunedOptionalLayers = prunedOptional,
            HandoffPromptPath = handoffPath,
            NextAction = nextAction
        };

        string jobsJsonPath = Path.Combine(taskDir, "layer_jobs.json");
        string manifestJson = JsonSerializer.Serialize(manifest, EgoJsonContext.Default.TaskPlanManifest);
        File.WriteAllText(jobsJsonPath, manifestJson, Encoding.UTF8);
        File.WriteAllText(handoffPath, BuildHandoffPromptMarkdown(manifest), Encoding.UTF8);

        return manifest;
    }

    public static SKBitmap DecodeAsRgba8888(string path)
    {
        using SKBitmap raw = SKBitmap.Decode(path)
            ?? throw new InvalidDataException($"Failed to decode image '{path}'.");

        if (raw.ColorType == SKColorType.Rgba8888 && raw.AlphaType == SKAlphaType.Unpremul)
        {
            return raw.Copy();
        }

        return ConvertToRgba8888Unpremul(raw);
    }

    public static SKBitmap ConvertToRgba8888Unpremul(SKBitmap source)
    {
        SKImageInfo targetInfo = new(source.Width, source.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        SKBitmap converted = new(targetInfo);
        using SKPixmap srcPixmap = source.PeekPixels()
            ?? throw new InvalidOperationException("Failed to access source bitmap pixels.");
        if (!srcPixmap.ReadPixels(targetInfo, converted.GetPixels(), converted.RowBytes, 0, 0))
        {
            throw new InvalidOperationException("Failed to convert bitmap pixels to RGBA8888 Unpremul.");
        }

        return converted;
    }

    public static SKBitmap ConvertToRgba8888Premul(SKBitmap source)
    {
        SKImageInfo targetInfo = new(source.Width, source.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        SKBitmap converted = new(targetInfo);
        using SKPixmap srcPixmap = source.PeekPixels()
            ?? throw new InvalidOperationException("Failed to access source bitmap pixels.");
        if (!srcPixmap.ReadPixels(targetInfo, converted.GetPixels(), converted.RowBytes, 0, 0))
        {
            throw new InvalidOperationException("Failed to convert bitmap pixels to RGBA8888 Premul.");
        }

        return converted;
    }

    public static void SavePng(SKBitmap bitmap, string outputPath)
    {
        string? dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        using SKImage image = SKImage.FromBitmap(bitmap);
        using SKData data = image.Encode(SKEncodedImageFormat.Png, 100);
        using FileStream fs = new(outputPath, FileMode.Create, FileAccess.Write, FileShare.None);
        data.SaveTo(fs);
    }

    /// <summary>
    /// Classifies image background by inspecting border alpha and computing SIMD color variance
    /// along the canvas perimeter.
    /// </summary>
    internal static BackgroundType ClassifyBackground(SKBitmap bitmap, out byte bgR, out byte bgG, out byte bgB)
    {
        bgR = 255;
        bgG = 255;
        bgB = 255;

        int w = bitmap.Width;
        int h = bitmap.Height;
        ReadOnlySpan<byte> pixels = GetPixelSpan(bitmap);

        int borderTransparent = 0;
        int borderTotal = 0;
        List<float> rSamples = new((w + h) * 2);
        List<float> gSamples = new((w + h) * 2);
        List<float> bSamples = new((w + h) * 2);

        void SamplePixel(ReadOnlySpan<byte> px, int x, int y)
        {
            int idx = ((y * w) + x) * 4;
            byte r = px[idx];
            byte g = px[idx + 1];
            byte b = px[idx + 2];
            byte a = px[idx + 3];
            borderTotal++;
            if (a <= 16)
            {
                borderTransparent++;
            }
            else
            {
                rSamples.Add(r);
                gSamples.Add(g);
                bSamples.Add(b);
            }
        }

        int stepX = System.Math.Max(1, w / 256);
        int stepY = System.Math.Max(1, h / 256);

        for (int x = 0; x < w; x += stepX)
        {
            SamplePixel(pixels, x, 0);
            SamplePixel(pixels, x, h - 1);
        }

        for (int y = 1; y < h - 1; y += stepY)
        {
            SamplePixel(pixels, 0, y);
            SamplePixel(pixels, w - 1, y);
        }

        // If >= 20% of perimeter is already transparent, treat as native RGBA
        if (borderTotal > 0 && (borderTransparent / (float)borderTotal) >= 0.20f)
        {
            return BackgroundType.NativeTransparent;
        }

        if (rSamples.Count < 8)
        {
            return BackgroundType.NativeTransparent;
        }

        // Sample top corners + upper perimeter (character may touch bottom border in bust/cowboy shots)
        List<float> topR = [];
        List<float> topG = [];
        List<float> topB = [];
        for (int x = 0; x < w; x += stepX)
        {
            int idx = x * 4;
            topR.Add(pixels[idx]);
            topG.Add(pixels[idx + 1]);
            topB.Add(pixels[idx + 2]);
        }

        int upperSideLimit = System.Math.Max(2, h / 2);
        for (int y = 0; y < upperSideLimit; y += stepY)
        {
            int leftIdx = (y * w) * 4;
            int rightIdx = ((y * w) + (w - 1)) * 4;
            topR.Add(pixels[leftIdx]);
            topG.Add(pixels[leftIdx + 1]);
            topB.Add(pixels[leftIdx + 2]);
            topR.Add(pixels[rightIdx]);
            topG.Add(pixels[rightIdx + 1]);
            topB.Add(pixels[rightIdx + 2]);
        }

        float meanR = ComputeMean(CollectionsMarshal.AsSpan(topR));
        float meanG = ComputeMean(CollectionsMarshal.AsSpan(topG));
        float meanB = ComputeMean(CollectionsMarshal.AsSpan(topB));

        float stdR = ComputeStdDev(CollectionsMarshal.AsSpan(topR), meanR);
        float stdG = ComputeStdDev(CollectionsMarshal.AsSpan(topG), meanG);
        float stdB = ComputeStdDev(CollectionsMarshal.AsSpan(topB), meanB);
        float combinedStd = (stdR + stdG + stdB) / 3f;

        if (combinedStd <= 14.0f)
        {
            bgR = (byte)System.Math.Clamp((int)MathF.Round(meanR), 0, 255);
            bgG = (byte)System.Math.Clamp((int)MathF.Round(meanG), 0, 255);
            bgB = (byte)System.Math.Clamp((int)MathF.Round(meanB), 0, 255);
            return BackgroundType.SolidStudioMatte;
        }

        return BackgroundType.ComplexScenic;
    }

    internal static void SanitizeEdgeAlphaNoise(SKBitmap bitmap)
    {
        Span<byte> pixels = GetPixelSpan(bitmap);
        for (int i = 0; i < pixels.Length; i += 4)
        {
            byte a = pixels[i + 3];
            if (a <= 2)
            {
                pixels[i] = 0;
                pixels[i + 1] = 0;
                pixels[i + 2] = 0;
                pixels[i + 3] = 0;
            }
            else if (a >= 252)
            {
                pixels[i + 3] = 255;
            }
        }
    }

    /// <summary>
    /// Border-seeded BFS flood-fill + anti-aliased edge color unmultiplication against uniform studio matte.
    /// Preserves internal white pixels (sclera, teeth, white aprons/frills) because flood-fill only traverses
    /// exterior pixels connected to the canvas border.
    /// </summary>
    internal static void StripSolidBackgroundWithUnmultiply(SKBitmap bitmap, byte bgR, byte bgG, byte bgB)
    {
        int w = bitmap.Width;
        int h = bitmap.Height;
        int count = w * h;
        Span<byte> pixels = GetPixelSpan(bitmap);

        byte[] isBg = new byte[count];
        Queue<int> queue = new((w + h) * 2);

        const float solidTolerance = 26f;

        bool MatchesBackground(ReadOnlySpan<byte> px, int pixelIndex)
        {
            int bi = pixelIndex * 4;
            float dr = px[bi] - bgR;
            float dg = px[bi + 1] - bgG;
            float db = px[bi + 2] - bgB;
            return MathF.Sqrt((dr * dr) + (dg * dg) + (db * db)) <= solidTolerance;
        }

        void TrySeed(ReadOnlySpan<byte> px, int x, int y)
        {
            int idx = (y * w) + x;
            if (isBg[idx] == 0 && MatchesBackground(px, idx))
            {
                isBg[idx] = 1;
                queue.Enqueue(idx);
            }
        }

        for (int x = 0; x < w; x++)
        {
            TrySeed(pixels, x, 0);
            TrySeed(pixels, x, h - 1);
        }

        for (int y = 0; y < h; y++)
        {
            TrySeed(pixels, 0, y);
            TrySeed(pixels, w - 1, y);
        }

        ReadOnlySpan<int> dx = [-1, 1, 0, 0];
        ReadOnlySpan<int> dy = [0, 0, -1, 1];

        while (queue.Count > 0)
        {
            int current = queue.Dequeue();
            int cx = current % w;
            int cy = current / w;

            for (int d = 0; d < 4; d++)
            {
                int nx = cx + dx[d];
                int ny = cy + dy[d];
                if ((uint)nx >= (uint)w || (uint)ny >= (uint)h)
                {
                    continue;
                }

                int next = (ny * w) + nx;
                if (isBg[next] == 0 && MatchesBackground(pixels, next))
                {
                    isBg[next] = 1;
                    queue.Enqueue(next);
                }
            }
        }

        // Clear confirmed exterior background pixels
        for (int i = 0; i < count; i++)
        {
            if (isBg[i] == 1)
            {
                int bi = i * 4;
                pixels[bi] = 0;
                pixels[bi + 1] = 0;
                pixels[bi + 2] = 0;
                pixels[bi + 3] = 0;
            }
        }

        // Edge color unmultiplication on 1-pixel boundary adjacent to stripped background
        const float edgeSoftThreshold = 72f;
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int idx = (y * w) + x;
                if (isBg[idx] == 1)
                {
                    continue;
                }

                bool touchesBg =
                    (x > 0 && isBg[idx - 1] == 1) ||
                    (x + 1 < w && isBg[idx + 1] == 1) ||
                    (y > 0 && isBg[idx - w] == 1) ||
                    (y + 1 < h && isBg[idx + w] == 1);

                if (!touchesBg)
                {
                    continue;
                }

                int bi = idx * 4;
                float r = pixels[bi];
                float g = pixels[bi + 1];
                float b = pixels[bi + 2];

                float dist = MathF.Sqrt(
                    ((r - bgR) * (r - bgR)) +
                    ((g - bgG) * (g - bgG)) +
                    ((b - bgB) * (b - bgB)));

                if (dist < edgeSoftThreshold)
                {
                    float alpha = System.Math.Clamp((dist - (solidTolerance * 0.5f)) / (edgeSoftThreshold - (solidTolerance * 0.5f)), 0.05f, 1f);
                    // Unmultiply matte: C_fg = (C_obs - (1 - alpha) * C_bg) / alpha
                    float invAlpha = 1f / alpha;
                    float fgR = (r - ((1f - alpha) * bgR)) * invAlpha;
                    float fgG = (g - ((1f - alpha) * bgG)) * invAlpha;
                    float fgB = (b - ((1f - alpha) * bgB)) * invAlpha;

                    pixels[bi] = (byte)System.Math.Clamp((int)MathF.Round(fgR), 0, 255);
                    pixels[bi + 1] = (byte)System.Math.Clamp((int)MathF.Round(fgG), 0, 255);
                    pixels[bi + 2] = (byte)System.Math.Clamp((int)MathF.Round(fgB), 0, 255);
                    pixels[bi + 3] = (byte)System.Math.Clamp((int)MathF.Round(alpha * 255f), 0, 255);
                }
            }
        }
    }

    public static PixelBbox ComputeSilhouetteMetrics(
        SKBitmap bitmap,
        out float? ankleMidpointX,
        out float? torsoCenterX)
    {
        int w = bitmap.Width;
        int h = bitmap.Height;
        ReadOnlySpan<byte> pixels = GetPixelSpan(bitmap);

        int minX = w;
        int minY = h;
        int maxX = -1;
        int maxY = -1;

        for (int y = 0; y < h; y++)
        {
            int rowBase = y * w * 4;
            for (int x = 0; x < w; x++)
            {
                if (pixels[rowBase + (x * 4) + 3] > 16)
                {
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }
        }

        if (maxX < minX || maxY < minY)
        {
            ankleMidpointX = null;
            torsoCenterX = null;
            return PixelBbox.Empty;
        }

        PixelBbox bbox = PixelBbox.FromMinMax(minX, minY, maxX + 1, maxY + 1);

        // Estimate ankle midpoint X from bottom 8% opaque band
        int ankleBandStart = System.Math.Max(minY, maxY - System.Math.Max(4, (int)(bbox.Height * 0.08f)));
        double ankleSumX = 0;
        long ankleCount = 0;
        for (int y = ankleBandStart; y <= maxY; y++)
        {
            int rowBase = y * w * 4;
            for (int x = minX; x <= maxX; x++)
            {
                if (pixels[rowBase + (x * 4) + 3] > 16)
                {
                    ankleSumX += x;
                    ankleCount++;
                }
            }
        }

        ankleMidpointX = ankleCount > 0 ? (float)(ankleSumX / ankleCount) : bbox.Center.X;

        // Estimate torso center X from 40%..65% vertical band
        int torsoStart = minY + (int)(bbox.Height * 0.40f);
        int torsoEnd = System.Math.Min(maxY, minY + (int)(bbox.Height * 0.65f));
        double torsoSumX = 0;
        long torsoCount = 0;
        for (int y = torsoStart; y <= torsoEnd; y++)
        {
            int rowBase = y * w * 4;
            for (int x = minX; x <= maxX; x++)
            {
                if (pixels[rowBase + (x * 4) + 3] > 16)
                {
                    torsoSumX += x;
                    torsoCount++;
                }
            }
        }

        torsoCenterX = torsoCount > 0 ? (float)(torsoSumX / torsoCount) : bbox.Center.X;
        return bbox;
    }

    internal static CharacterFramingMode ClassifyFraming(
        CanvasSize canvas,
        PixelBbox opaqueBounds,
        BackgroundType bgType,
        PngPromptMetadata promptMeta)
    {
        bool hasBustTag = HasAnyTag(promptMeta, ["upper body", "portrait", "bust", "close-up", "headshot"]);
        bool hasCowboyTag = HasAnyTag(promptMeta, ["cowboy shot", "half body", "thighs up", "knees up"]);
        bool hasFullBodyTag = HasAnyTag(promptMeta, ["full body", "standing", "whole body", "shoes", "boots", "feet"]);

        if (bgType == BackgroundType.ComplexScenic)
        {
            if (hasBustTag) return CharacterFramingMode.UpperBodyBust;
            if (hasCowboyTag) return CharacterFramingMode.CowboyShot;
            return CharacterFramingMode.FullBody;
        }

        bool touchesBottomBorder = !opaqueBounds.IsEmpty && (canvas.Height - opaqueBounds.Bottom) <= 4;
        if (!touchesBottomBorder)
        {
            return CharacterFramingMode.FullBody;
        }

        // Character bleeds across bottom canvas border -> cropped shot
        if (hasBustTag && !hasCowboyTag)
        {
            return CharacterFramingMode.UpperBodyBust;
        }

        if (hasCowboyTag)
        {
            return CharacterFramingMode.CowboyShot;
        }

        if (hasFullBodyTag)
        {
            return CharacterFramingMode.FullBody;
        }

        // Aspect / width-to-height heuristic on cropped silhouettes
        float widthToHeight = opaqueBounds.Height > 0
            ? opaqueBounds.Width / (float)opaqueBounds.Height
            : 1f;

        return widthToHeight >= 0.72f
            ? CharacterFramingMode.UpperBodyBust
            : CharacterFramingMode.CowboyShot;
    }

    private static (List<LayerDecompositionJob> Jobs, List<string> PrunedOptional) BuildLayerJobs(
        CanvasSize canvas,
        BackgroundType bgType,
        CharacterFramingMode framing,
        PngPromptMetadata promptMeta,
        SourceIntakeOptions options)
    {
        List<LayerDecompositionJob> jobs = [];
        List<string> pruned = [];
        bool pinBottom = framing is CharacterFramingMode.CowboyShot or CharacterFramingMode.UpperBodyBust;

        if (bgType == BackgroundType.ComplexScenic)
        {
            jobs.Add(new LayerDecompositionJob
            {
                Round = 0,
                RoundName = "cutout",
                LayerId = "source_cutout",
                OutputFile = "00_source_cutout.png",
                FolderGroup = "Source",
                ZOrder = 0,
                RequiredCapability = "image_generation",
                IsCutoutStage = true,
                PromptInstruction = $"Extract ONLY the foreground character on a pure transparent RGBA background at exact {canvas.Width}x{canvas.Height} in-place alignment with zero cropping or scaling."
            });
        }

        // Round 1: body (with rounded joint caps; omit legs on cropped framing)
        jobs.Add(CreateJob(1, "body", "body_torso", "Body", 20, pinBottom, "None", null,
            $"Isolate the torso, neck base, and main outfit on transparent RGBA at exact {canvas.Width}x{canvas.Height} in-place alignment. Extend neck socket and shoulder sockets with rounded circular joint caps."));
        jobs.Add(CreateJob(1, "body", "arm_l", "Body", 25, pinBottom, "None", null,
            $"Isolate the character's left arm and sleeve on transparent RGBA at exact {canvas.Width}x{canvas.Height} alignment with a rounded circular shoulder overlap cap."));
        jobs.Add(CreateJob(1, "body", "arm_r", "Body", 26, pinBottom, "None", null,
            $"Isolate the character's right arm and sleeve on transparent RGBA at exact {canvas.Width}x{canvas.Height} alignment with a rounded circular shoulder overlap cap."));

        if (framing == CharacterFramingMode.FullBody)
        {
            jobs.Add(CreateJob(1, "body", "leg_l", "Body", 14, false, "None", null,
                $"Isolate the character's left leg and footwear on transparent RGBA at exact {canvas.Width}x{canvas.Height} alignment with a rounded hip overlap cap."));
            jobs.Add(CreateJob(1, "body", "leg_r", "Body", 15, false, "None", null,
                $"Isolate the character's right leg and footwear on transparent RGBA at exact {canvas.Width}x{canvas.Height} alignment with a rounded hip overlap cap."));
        }
        else
        {
            pruned.Add("leg_l");
            pruned.Add("leg_r");
        }

        // Dynamic optional layers based on prompt tags & explicit overrides
        foreach ((string layerId, string folderGroup, int zOrder, string[] keywords) in OptionalLayerSpecs)
        {
            bool forcedInclude = options.IncludeOptionalLayers.Contains(layerId);
            bool forcedExclude = options.ExcludeOptionalLayers.Contains(layerId);
            bool matchedTag = HasAnyTag(promptMeta, keywords);

            if (forcedInclude || (!forcedExclude && matchedTag))
            {
                int round = folderGroup == "Hair" ? 2 : 1;
                string roundName = round == 2 ? "head_hair" : "body";
                jobs.Add(CreateJob(round, roundName, layerId, folderGroup, zOrder, pinBottom && layerId is "cape" or "apron", "None", null,
                    $"Isolate ONLY the '{layerId}' accessory/part on transparent RGBA at exact {canvas.Width}x{canvas.Height} in-place alignment with clean attachment overlap."));
            }
            else
            {
                pruned.Add(layerId);
            }
        }

        // Round 2: head_hair
        jobs.Add(CreateJob(2, "head_hair", "hair_back", "Hair", 10, pinBottom, "None", null,
            $"Isolate back hair volume behind the head and shoulders on transparent RGBA at exact {canvas.Width}x{canvas.Height} alignment."));
        jobs.Add(CreateJob(2, "head_hair", "head_base", "Head", 40, false, "None", null,
            $"Isolate clean face/head skin silhouette WITHOUT eyes, eyebrows, mouth, or front bangs on transparent RGBA at exact {canvas.Width}x{canvas.Height} alignment."));
        jobs.Add(CreateJob(2, "head_hair", "hair_side_l", "Hair", 78, false, "None", null,
            $"Isolate left side hair locks on transparent RGBA at exact {canvas.Width}x{canvas.Height} alignment with rounded hair root overlap."));
        jobs.Add(CreateJob(2, "head_hair", "hair_side_r", "Hair", 79, false, "None", null,
            $"Isolate right side hair locks on transparent RGBA at exact {canvas.Width}x{canvas.Height} alignment with rounded hair root overlap."));
        jobs.Add(CreateJob(2, "head_hair", "hair_front", "Hair", 80, false, "WriteMask", "mask_bangs",
            $"Isolate front bangs on transparent RGBA at exact {canvas.Width}x{canvas.Height} alignment."));

        // Round 3: eyes_mouth (split left/right eyes + stencil hints)
        jobs.Add(CreateJob(3, "eyes_mouth", "eye_l_sclera", "Eyes", 50, false, "WriteMask", "mask_eye_l",
            $"Isolate ONLY floating left eye white sclera on transparent RGBA at exact {canvas.Width}x{canvas.Height} alignment without head outlines or text."));
        jobs.Add(CreateJob(3, "eyes_mouth", "eye_l_iris", "Eyes", 52, false, "ClipInside", "mask_eye_l",
            $"Isolate ONLY floating left eye iris/pupil on transparent RGBA at exact {canvas.Width}x{canvas.Height} alignment without sclera or outlines."));
        jobs.Add(CreateJob(3, "eyes_mouth", "eye_l_lash", "Eyes", 54, false, "None", null,
            $"Isolate ONLY floating left eyelashes and eyelid crease on transparent RGBA at exact {canvas.Width}x{canvas.Height} alignment."));

        jobs.Add(CreateJob(3, "eyes_mouth", "eye_r_sclera", "Eyes", 51, false, "WriteMask", "mask_eye_r",
            $"Isolate ONLY floating right eye white sclera on transparent RGBA at exact {canvas.Width}x{canvas.Height} alignment without head outlines or text."));
        jobs.Add(CreateJob(3, "eyes_mouth", "eye_r_iris", "Eyes", 53, false, "ClipInside", "mask_eye_r",
            $"Isolate ONLY floating right eye iris/pupil on transparent RGBA at exact {canvas.Width}x{canvas.Height} alignment without sclera or outlines."));
        jobs.Add(CreateJob(3, "eyes_mouth", "eye_r_lash", "Eyes", 55, false, "None", null,
            $"Isolate ONLY floating right eyelashes and eyelid crease on transparent RGBA at exact {canvas.Width}x{canvas.Height} alignment."));

        jobs.Add(CreateJob(3, "eyes_mouth", "brow_l", "Brows", 82, false, "ClipInside", "mask_bangs",
            $"Isolate ONLY floating left eyebrow on transparent RGBA at exact {canvas.Width}x{canvas.Height} alignment (renders through bangs via stencil)."));
        jobs.Add(CreateJob(3, "eyes_mouth", "brow_r", "Brows", 83, false, "ClipInside", "mask_bangs",
            $"Isolate ONLY floating right eyebrow on transparent RGBA at exact {canvas.Width}x{canvas.Height} alignment (renders through bangs via stencil)."));

        jobs.Add(CreateJob(3, "eyes_mouth", "mouth", "Mouth", 58, false, "None", null,
            $"Isolate ONLY floating mouth/lips on transparent RGBA at exact {canvas.Width}x{canvas.Height} alignment without face outline."));

        // Round 4: expressions (translucent blush unmultiplied in QA)
        LayerDecompositionJob blushJob = CreateJob(4, "expressions", "cheek_blush", "Expressions", 45, false, "None", null,
            $"Isolate ONLY translucent cheek blush marks on transparent RGBA at exact {canvas.Width}x{canvas.Height} alignment without white matte background.");
        blushJob.IsTranslucentBlush = true;
        jobs.Add(blushJob);

        jobs.Sort(static (a, b) => a.Round != b.Round ? a.Round.CompareTo(b.Round) : a.ZOrder.CompareTo(b.ZOrder));
        return (jobs, pruned);
    }

    private static LayerDecompositionJob CreateJob(
        int round,
        string roundName,
        string layerId,
        string folderGroup,
        int zOrder,
        bool pinBottomEdge,
        string stencilModeHint,
        string? stencilMaskTarget,
        string promptInstruction) =>
        new()
        {
            Round = round,
            RoundName = roundName,
            LayerId = layerId,
            OutputFile = $"raw_layers/{zOrder:D2}_{layerId}.png",
            FolderGroup = folderGroup,
            ZOrder = zOrder,
            RequiredCapability = "image_generation",
            PinBottomEdge = pinBottomEdge,
            StencilModeHint = stencilModeHint,
            StencilMaskTarget = stencilMaskTarget,
            PromptInstruction = promptInstruction
        };

    private static bool HasAnyTag(PngPromptMetadata meta, ReadOnlySpan<string> keywords)
    {
        foreach (string tag in meta.NormalizedTags)
        {
            foreach (string kw in keywords)
            {
                if (tag.Contains(kw, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static string BuildHandoffPromptMarkdown(TaskPlanManifest manifest)
    {
        StringBuilder sb = new();
        sb.AppendLine($"# EgoBone Multi-Agent Layer Generation Handoff (`{manifest.TaskId}`)");
        sb.AppendLine();
        sb.AppendLine($"- **Source Image**: `{manifest.SourceImagePath}`");
        sb.AppendLine($"- **Clean Reference**: `{manifest.CleanSourcePath ?? "(Run Stage-0 cutout first)"}`");
        sb.AppendLine($"- **Canvas**: `{manifest.Canvas.Width} x {manifest.Canvas.Height}`");
        sb.AppendLine($"- **Detected Background**: `{manifest.Background}`");
        sb.AppendLine($"- **Detected Framing**: `{manifest.Framing}` (Root Origin Image Px: `{manifest.RootOriginImagePx.X:F1}, {manifest.RootOriginImagePx.Y:F1}`)");
        sb.AppendLine($"- **Max Concurrent Layer Jobs**: `{manifest.MaxConcurrentJobs}`");
        sb.AppendLine();
        sb.AppendLine("## Rules for Image-Capable Agent / Local ComfyUI Pipeline");
        sb.AppendLine("1. Every output PNG MUST be exact full-canvas RGBA (`W x H`) registered pixel-for-pixel to `00_source_clean.png`.");
        sb.AppendLine("2. Never crop, recenter, or add text/borders/checkerboards.");
        sb.AppendLine("3. Generate in progressive round order (`0 -> 1 -> 2 -> 3 -> 4`), at most 3 layers concurrently.");
        sb.AppendLine("4. Once `raw_layers/*.png` are populated, resume with `egobone_verify_layers` (or `egobone verify <taskDir> --json`).");
        sb.AppendLine();
        sb.AppendLine("## Scheduled Layer Jobs");
        foreach (LayerDecompositionJob job in manifest.Jobs)
        {
            sb.AppendLine($"- **[Round {job.Round}: {job.RoundName}] `{job.OutputFile}`** (Z={job.ZOrder}, Folder={job.FolderGroup}, Stencil={job.StencilModeHint}): {job.PromptInstruction}");
        }

        return sb.ToString();
    }

    private static float ComputeMean(ReadOnlySpan<float> values) =>
        values.Length == 0 ? 0f : TensorPrimitives.Sum(values) / values.Length;

    private static float ComputeStdDev(ReadOnlySpan<float> values, float mean)
    {
        if (values.Length <= 1)
        {
            return 0f;
        }

        double sumSq = 0;
        for (int i = 0; i < values.Length; i++)
        {
            double diff = values[i] - mean;
            sumSq += diff * diff;
        }

        return (float)System.Math.Sqrt(sumSq / values.Length);
    }

    public static unsafe Span<byte> GetPixelSpan(SKBitmap bitmap)
    {
        IntPtr ptr = bitmap.GetPixels();
        return new Span<byte>((void*)ptr, bitmap.ByteCount);
    }

    private static string SanitizeId(string input)
    {
        StringBuilder sb = new(input.Length);
        foreach (char c in input)
        {
            if (char.IsLetterOrDigit(c) || c is '-' or '_')
            {
                sb.Append(char.ToLowerInvariant(c));
            }
            else if (sb.Length > 0 && sb[^1] != '_')
            {
                sb.Append('_');
            }
        }

        return sb.Length > 0 ? sb.ToString().Trim('_') : "task";
    }
}
