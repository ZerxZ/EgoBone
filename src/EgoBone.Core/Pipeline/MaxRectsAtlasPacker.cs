using EgoBone.Core.Math;
using SkiaSharp;

namespace EgoBone.Core.Pipeline;

public sealed record AtlasSourceSprite(
    string Name,
    PixelBbox SourceBounds,
    SKBitmap CroppedBitmap);

public sealed record PackedAtlasResult(
    CanvasSize AtlasSize,
    Dictionary<string, AtlasRegion> Regions,
    byte[] EncodedBytes,
    string Format);

/// <summary>
/// Clean-room MaxRects Best-Short-Side-Fit (BSSF) 2D bin packer for .ebone and Spine texture atlases.
/// </summary>
public static class MaxRectsAtlasPacker
{
    private readonly record struct Rect(int X, int Y, int Width, int Height)
    {
        public int Right => X + Width;
        public int Bottom => Y + Height;
    }

    public static PackedAtlasResult Pack(
        IReadOnlyList<AtlasSourceSprite> sprites,
        string format = "webp",
        int padding = 2,
        int maxAtlasDimension = 4096)
    {
        if (sprites.Count == 0)
        {
            using SKBitmap empty = new(new SKImageInfo(64, 64, SKColorType.Rgba8888, SKAlphaType.Unpremul));
            return new PackedAtlasResult(
                new CanvasSize(64, 64),
                new Dictionary<string, AtlasRegion>(StringComparer.Ordinal),
                EncodeBitmap(empty, format),
                NormalizeFormat(format));
        }

        // Sort largest area first for compact BSSF packing
        List<AtlasSourceSprite> sorted = [.. sprites.OrderByDescending(static s => (long)s.CroppedBitmap.Width * s.CroppedBitmap.Height)];

        int[] candidateSizes = [256, 512, 1024, 2048, 4096];
        Dictionary<string, AtlasRegion>? packedRegions = null;
        int chosenWidth = 512;
        int chosenHeight = 512;

        foreach (int dim in candidateSizes)
        {
            if (dim > maxAtlasDimension)
            {
                break;
            }

            if (TryPackIntoBin(sorted, dim, dim, padding, out Dictionary<string, AtlasRegion> candidate))
            {
                packedRegions = candidate;
                chosenWidth = dim;
                chosenHeight = dim;
                break;
            }
        }

        if (packedRegions is null)
        {
            throw new InvalidOperationException($"Unable to pack {sprites.Count} sprites within {maxAtlasDimension}x{maxAtlasDimension} atlas.");
        }

        using SKBitmap atlasBitmap = new(new SKImageInfo(chosenWidth, chosenHeight, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        Span<byte> atlasPixels = EgoBone.Core.Intake.SourceIntakeAnalyzer.GetPixelSpan(atlasBitmap);
        atlasPixels.Clear();

        foreach (AtlasSourceSprite sprite in sorted)
        {
            AtlasRegion region = packedRegions[sprite.Name];
            using SKBitmap bled = sprite.CroppedBitmap.Copy();
            AlphaBleedProcessor.ExpandTransparentRgb(bled, radius: 4);

            ReadOnlySpan<byte> src = EgoBone.Core.Intake.SourceIntakeAnalyzer.GetPixelSpan(bled);
            int copyRowBytes = region.Width * 4;
            for (int y = 0; y < region.Height; y++)
            {
                int srcOff = y * copyRowBytes;
                int dstOff = ((region.Y + y) * chosenWidth + region.X) * 4;
                src.Slice(srcOff, copyRowBytes).CopyTo(atlasPixels.Slice(dstOff, copyRowBytes));
            }
        }

        string normalizedFormat = NormalizeFormat(format);
        byte[] encoded = EncodeBitmap(atlasBitmap, normalizedFormat);

        return new PackedAtlasResult(
            new CanvasSize(chosenWidth, chosenHeight),
            packedRegions,
            encoded,
            normalizedFormat);
    }

    private static bool TryPackIntoBin(
        IReadOnlyList<AtlasSourceSprite> sprites,
        int binWidth,
        int binHeight,
        int padding,
        out Dictionary<string, AtlasRegion> placements)
    {
        placements = new Dictionary<string, AtlasRegion>(sprites.Count, StringComparer.Ordinal);
        List<Rect> freeRects = [new Rect(0, 0, binWidth, binHeight)];

        foreach (AtlasSourceSprite sprite in sprites)
        {
            int w = sprite.CroppedBitmap.Width + padding;
            int h = sprite.CroppedBitmap.Height + padding;

            int bestShortSideFit = int.MaxValue;
            int bestLongSideFit = int.MaxValue;
            Rect bestNode = default;
            bool found = false;

            for (int i = 0; i < freeRects.Count; i++)
            {
                Rect free = freeRects[i];
                if (free.Width >= w && free.Height >= h)
                {
                    int leftoverH = System.Math.Abs(free.Width - w);
                    int leftoverV = System.Math.Abs(free.Height - h);
                    int shortSideFit = System.Math.Min(leftoverH, leftoverV);
                    int longSideFit = System.Math.Max(leftoverH, leftoverV);

                    if (shortSideFit < bestShortSideFit ||
                        (shortSideFit == bestShortSideFit && longSideFit < bestLongSideFit))
                    {
                        bestNode = new Rect(free.X, free.Y, w, h);
                        bestShortSideFit = shortSideFit;
                        bestLongSideFit = longSideFit;
                        found = true;
                    }
                }
            }

            if (!found)
            {
                return false;
            }

            SplitFreeRects(freeRects, bestNode);
            PruneContainedFreeRects(freeRects);

            placements[sprite.Name] = new AtlasRegion(
                bestNode.X,
                bestNode.Y,
                sprite.CroppedBitmap.Width,
                sprite.CroppedBitmap.Height,
                rotated: false);
        }

        return true;
    }

    private static void SplitFreeRects(List<Rect> freeRects, Rect used)
    {
        for (int i = freeRects.Count - 1; i >= 0; i--)
        {
            Rect free = freeRects[i];
            if (used.X >= free.Right || used.Right <= free.X || used.Y >= free.Bottom || used.Bottom <= free.Y)
            {
                continue;
            }

            freeRects.RemoveAt(i);

            if (used.Y > free.Y && used.Y < free.Bottom)
            {
                freeRects.Add(new Rect(free.X, free.Y, free.Width, used.Y - free.Y));
            }

            if (used.Bottom < free.Bottom)
            {
                freeRects.Add(new Rect(free.X, used.Bottom, free.Width, free.Bottom - used.Bottom));
            }

            if (used.X > free.X && used.X < free.Right)
            {
                freeRects.Add(new Rect(free.X, free.Y, used.X - free.X, free.Height));
            }

            if (used.Right < free.Right)
            {
                freeRects.Add(new Rect(used.Right, free.Y, free.Right - used.Right, free.Height));
            }
        }
    }

    private static void PruneContainedFreeRects(List<Rect> freeRects)
    {
        for (int i = 0; i < freeRects.Count; i++)
        {
            for (int j = i + 1; j < freeRects.Count; j++)
            {
                if (IsContainedIn(freeRects[i], freeRects[j]))
                {
                    freeRects.RemoveAt(i);
                    i--;
                    break;
                }

                if (IsContainedIn(freeRects[j], freeRects[i]))
                {
                    freeRects.RemoveAt(j);
                    j--;
                }
            }
        }
    }

    private static bool IsContainedIn(Rect a, Rect b) =>
        a.X >= b.X && a.Y >= b.Y && a.Right <= b.Right && a.Bottom <= b.Bottom;

    private static string NormalizeFormat(string format) =>
        string.Equals(format, "png", StringComparison.OrdinalIgnoreCase) ? "png" : "webp";

    private static byte[] EncodeBitmap(SKBitmap bitmap, string format)
    {
        using SKImage image = SKImage.FromBitmap(bitmap);
        SKEncodedImageFormat skFmt = string.Equals(format, "png", StringComparison.OrdinalIgnoreCase)
            ? SKEncodedImageFormat.Png
            : SKEncodedImageFormat.Webp;
        int quality = skFmt == SKEncodedImageFormat.Png ? 100 : 95;
        using SKData data = image.Encode(skFmt, quality)
            ?? image.Encode(SKEncodedImageFormat.Png, 100)
            ?? throw new InvalidOperationException("Failed to encode atlas bitmap.");
        return data.ToArray();
    }
}
