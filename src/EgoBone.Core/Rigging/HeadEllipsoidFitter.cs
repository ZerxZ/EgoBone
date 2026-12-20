using EgoBone.Core.Math;
using EgoBone.Core.Models;

namespace EgoBone.Core.Rigging;

/// <summary>
/// Fits a 3D head ellipsoid to the head region and bakes a deterministic 5x5 (25-pose)
/// ParamAngleX / ParamAngleY parallax deformation grid.
/// </summary>
public static class HeadEllipsoidFitter
{
    private static readonly float[] DefaultAngleStops = [-30f, -15f, 0f, 15f, 30f];

    /// <summary>
    /// Slot depth profile in normalized ellipsoid Z coordinates ([-1, +1]):
    /// back hair sits behind center (-0.65), face at front (+0.45), eyes/mouth/nose at front surface (+0.78..+0.92),
    /// front bangs slightly forward (+0.98).
    /// </summary>
    public static EgoHeadPose25Grid FitAndBake25Poses(
        PixelBbox headBoundsPx,
        IReadOnlyDictionary<string, float> slotDepthFactors)
    {
        float rx = System.Math.Max(16f, headBoundsPx.Width * 0.5f);
        float ry = System.Math.Max(16f, headBoundsPx.Height * 0.5f);
        float rz = (rx + ry) * 0.45f;

        EgoHeadPose25Grid grid = new()
        {
            AngleXStops = [.. DefaultAngleStops],
            AngleYStops = [.. DefaultAngleStops],
            EllipsoidRadiusX = rx,
            EllipsoidRadiusY = ry,
            EllipsoidRadiusZ = rz
        };

        for (int gy = 0; gy < DefaultAngleStops.Length; gy++)
        {
            float angleYDeg = DefaultAngleStops[gy];
            float pitchRad = angleYDeg * (MathF.PI / 180f);
            float sinPitch = MathF.Sin(pitchRad);
            float cosPitch = MathF.Cos(pitchRad);

            for (int gx = 0; gx < DefaultAngleStops.Length; gx++)
            {
                float angleXDeg = DefaultAngleStops[gx];
                float yawRad = angleXDeg * (MathF.PI / 180f);
                float sinYaw = MathF.Sin(yawRad);
                float cosYaw = MathF.Cos(yawRad);

                EgoHeadPoseSample sample = new()
                {
                    GridX = gx,
                    GridY = gy,
                    AngleXDegrees = angleXDeg,
                    AngleYDegrees = angleYDeg
                };

                foreach ((string slotId, float normalizedZ) in slotDepthFactors)
                {
                    float z = normalizedZ * rz;

                    // Rotate (0, 0, z) by yaw (around Y) then pitch (around X)
                    float offsetX = z * sinYaw;
                    float zAfterYaw = z * cosYaw;
                    float offsetY = zAfterYaw * sinPitch;

                    // Subtle foreshortening scale for frontal facial layers
                    float foreshortenX = normalizedZ >= 0f
                        ? 1f - ((1f - cosYaw) * 0.35f * normalizedZ)
                        : 1f;
                    float foreshortenY = normalizedZ >= 0f
                        ? 1f - ((1f - cosPitch) * 0.30f * normalizedZ)
                        : 1f;

                    sample.SlotOffsets[slotId] = new Vec2(offsetX, offsetY);
                    sample.SlotScales[slotId] = new Vec2(foreshortenX, foreshortenY);
                }

                grid.Samples.Add(sample);
            }
        }

        return grid;
    }

    /// <summary>
    /// Bilinearly evaluates the baked 25-pose grid at arbitrary (angleX, angleY) in [-30, +30] degrees.
    /// </summary>
    public static (Vec2 Offset, Vec2 Scale) EvaluateSlot(
        EgoHeadPose25Grid grid,
        string slotId,
        float angleXDegrees,
        float angleYDegrees)
    {
        if (grid.Samples.Count == 0 || grid.AngleXStops.Length < 2 || grid.AngleYStops.Length < 2)
        {
            return (Vec2.Zero, Vec2.One);
        }

        float clampedX = System.Math.Clamp(angleXDegrees, grid.AngleXStops[0], grid.AngleXStops[^1]);
        float clampedY = System.Math.Clamp(angleYDegrees, grid.AngleYStops[0], grid.AngleYStops[^1]);

        (int x0, int x1, float tx) = FindBracket(grid.AngleXStops, clampedX);
        (int y0, int y1, float ty) = FindBracket(grid.AngleYStops, clampedY);

        int cols = grid.AngleXStops.Length;
        EgoHeadPoseSample s00 = grid.Samples[(y0 * cols) + x0];
        EgoHeadPoseSample s10 = grid.Samples[(y0 * cols) + x1];
        EgoHeadPoseSample s01 = grid.Samples[(y1 * cols) + x0];
        EgoHeadPoseSample s11 = grid.Samples[(y1 * cols) + x1];

        Vec2 o00 = s00.SlotOffsets.GetValueOrDefault(slotId, Vec2.Zero);
        Vec2 o10 = s10.SlotOffsets.GetValueOrDefault(slotId, Vec2.Zero);
        Vec2 o01 = s01.SlotOffsets.GetValueOrDefault(slotId, Vec2.Zero);
        Vec2 o11 = s11.SlotOffsets.GetValueOrDefault(slotId, Vec2.Zero);

        Vec2 sc00 = s00.SlotScales.GetValueOrDefault(slotId, Vec2.One);
        Vec2 sc10 = s10.SlotScales.GetValueOrDefault(slotId, Vec2.One);
        Vec2 sc01 = s01.SlotScales.GetValueOrDefault(slotId, Vec2.One);
        Vec2 sc11 = s11.SlotScales.GetValueOrDefault(slotId, Vec2.One);

        Vec2 offset = Vec2.Lerp(Vec2.Lerp(o00, o10, tx), Vec2.Lerp(o01, o11, tx), ty);
        Vec2 scale = Vec2.Lerp(Vec2.Lerp(sc00, sc10, tx), Vec2.Lerp(sc01, sc11, tx), ty);
        return (offset, scale);
    }

    private static (int Index0, int Index1, float T) FindBracket(float[] stops, float value)
    {
        for (int i = 0; i < stops.Length - 1; i++)
        {
            if (value <= stops[i + 1] || i == stops.Length - 2)
            {
                float span = stops[i + 1] - stops[i];
                float t = span > 1e-6f ? System.Math.Clamp((value - stops[i]) / span, 0f, 1f) : 0f;
                return (i, i + 1, t);
            }
        }

        return (0, 0, 0f);
    }
}
