using EgoBone.Core.Intake;
using SkiaSharp;

namespace EgoBone.Core.Pipeline;

/// <summary>
/// Clean-room RGB Alpha Bleed processor (inspired by StandRig's expandTransparentRgb).
/// Dilates visible edge RGB colors outward into fully transparent pixels (alpha == 0)
/// so GPU bilinear texture filtering (gl.LINEAR) never samples dark black fringes along anime outlines.
/// </summary>
public static class AlphaBleedProcessor
{
    public static int ExpandTransparentRgb(SKBitmap bitmap, int radius = 4, byte alphaThreshold = 0)
    {
        int w = bitmap.Width;
        int h = bitmap.Height;
        int clampedRadius = System.Math.Clamp(radius, 1, 16);
        Span<byte> pixels = SourceIntakeAnalyzer.GetPixelSpan(bitmap);

        byte[] known = new byte[w * h];
        for (int p = 0; p < known.Length; p++)
        {
            if (pixels[(p * 4) + 3] > alphaThreshold)
            {
                known[p] = 1;
            }
        }

        byte[] next = new byte[w * h];
        int filledTotal = 0;

        for (int step = 0; step < clampedRadius; step++)
        {
            Buffer.BlockCopy(known, 0, next, 0, known.Length);
            int filledThisStep = 0;

            for (int y = 0; y < h; y++)
            {
                int rowBase = y * w;
                for (int x = 0; x < w; x++)
                {
                    int p = rowBase + x;
                    if (known[p] != 0)
                    {
                        continue;
                    }

                    int rSum = 0;
                    int gSum = 0;
                    int bSum = 0;
                    int samples = 0;

                    for (int dy = -1; dy <= 1; dy++)
                    {
                        int ny = y + dy;
                        if ((uint)ny >= (uint)h) continue;
                        int nRow = ny * w;
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            if (dx == 0 && dy == 0) continue;
                            int nx = x + dx;
                            if ((uint)nx >= (uint)w) continue;
                            int np = nRow + nx;
                            if (known[np] == 0) continue;

                            int nIdx = np * 4;
                            rSum += pixels[nIdx];
                            gSum += pixels[nIdx + 1];
                            bSum += pixels[nIdx + 2];
                            samples++;
                        }
                    }

                    if (samples == 0)
                    {
                        continue;
                    }

                    int idx = p * 4;
                    pixels[idx] = (byte)(rSum / samples);
                    pixels[idx + 1] = (byte)(gSum / samples);
                    pixels[idx + 2] = (byte)(bSum / samples);
                    next[p] = 1;
                    filledThisStep++;
                }
            }

            (known, next) = (next, known);
            filledTotal += filledThisStep;
            if (filledThisStep == 0)
            {
                break;
            }
        }

        return filledTotal;
    }
}
