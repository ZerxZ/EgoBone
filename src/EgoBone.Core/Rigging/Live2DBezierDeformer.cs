using EgoBone.Core.Math;

namespace EgoBone.Core.Rigging;

/// <summary>
/// Clean-room Live2D-compatible Bernstein Cubic Bezier deformers:
/// - 4x4 Cubic Bezier Surface FFD (cheek puff, jaw opening, back-hair/skirt S-waves)
/// - 1D Cubic Bezier Path Deformer (upper eyelashes, eyebrow arch/furrow, open mouth lip lines)
/// </summary>
public static class Live2DBezierDeformer
{
    /// <summary>
    /// Evaluates the 4 cubic Bernstein basis weights B0(t)..B3(t) for t in [0, 1].
    /// </summary>
    public static void EvaluateCubicBernstein(float t, out float b0, out float b1, out float b2, out float b3)
    {
        float u = System.Math.Clamp(t, 0f, 1f);
        float om = 1f - u;
        float om2 = om * om;
        float u2 = u * u;
        b0 = om2 * om;
        b1 = 3f * om2 * u;
        b2 = 3f * om * u2;
        b3 = u2 * u;
    }

    /// <summary>
    /// Evaluates a 4x4 Cubic Bezier surface offset lattice (16 row-major control-point deltas)
    /// at normalized coordinates (u, v) in [0, 1] x [0, 1].
    /// </summary>
    public static Vec2 EvaluateSurfaceOffset4x4(ReadOnlySpan<Vec2> controlPointDeltas16, float u, float v)
    {
        if (controlPointDeltas16.Length < 16)
        {
            throw new ArgumentException("4x4 Cubic Bezier surface requires 16 control point deltas.", nameof(controlPointDeltas16));
        }

        EvaluateCubicBernstein(u, out float bu0, out float bu1, out float bu2, out float bu3);
        EvaluateCubicBernstein(v, out float bv0, out float bv1, out float bv2, out float bv3);

        ReadOnlySpan<float> bu = [bu0, bu1, bu2, bu3];
        ReadOnlySpan<float> bv = [bv0, bv1, bv2, bv3];

        float dx = 0f;
        float dy = 0f;
        for (int row = 0; row < 4; row++)
        {
            float wv = bv[row];
            int rowBase = row * 4;
            for (int col = 0; col < 4; col++)
            {
                float w = wv * bu[col];
                Vec2 cp = controlPointDeltas16[rowBase + col];
                dx += cp.X * w;
                dy += cp.Y * w;
            }
        }

        return new Vec2(dx, dy);
    }

    /// <summary>
    /// Evaluates a 1D Cubic Bezier path offset along 4 control points (ideal for brow arch, lash curve, lip curve).
    /// </summary>
    public static Vec2 EvaluatePathOffset1D(Vec2 p0, Vec2 p1, Vec2 p2, Vec2 p3, float t)
    {
        EvaluateCubicBernstein(t, out float b0, out float b1, out float b2, out float b3);
        return new Vec2(
            (p0.X * b0) + (p1.X * b1) + (p2.X * b2) + (p3.X * b3),
            (p0.Y * b0) + (p1.Y * b1) + (p2.Y * b2) + (p3.Y * b3));
    }
}
