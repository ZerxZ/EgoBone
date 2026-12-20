using System.Numerics;

namespace EgoBone.Core.Math;

/// <summary>
/// Two-dimensional floating-point vector value type used across EgoBone geometry and rigs.
/// </summary>
public readonly record struct Vec2(float X, float Y)
{
    public static Vec2 Zero => new(0f, 0f);
    public static Vec2 One => new(1f, 1f);
    public static Vec2 UnitX => new(1f, 0f);
    public static Vec2 UnitY => new(0f, 1f);

    public float LengthSquared => (X * X) + (Y * Y);
    public float Length => MathF.Sqrt(LengthSquared);

    public Vec2 Normalized()
    {
        float len = Length;
        return len > 1e-6f ? new Vec2(X / len, Y / len) : Zero;
    }

    public Vector2 ToVector2() => new(X, Y);

    public static Vec2 FromVector2(Vector2 value) => new(value.X, value.Y);

    public static float Distance(Vec2 a, Vec2 b) => (a - b).Length;

    public static float Dot(Vec2 a, Vec2 b) => (a.X * b.X) + (a.Y * b.Y);

    public static Vec2 Lerp(Vec2 a, Vec2 b, float t) =>
        new(a.X + ((b.X - a.X) * t), a.Y + ((b.Y - a.Y) * t));

    public static Vec2 operator +(Vec2 a, Vec2 b) => new(a.X + b.X, a.Y + b.Y);
    public static Vec2 operator -(Vec2 a, Vec2 b) => new(a.X - b.X, a.Y - b.Y);
    public static Vec2 operator -(Vec2 v) => new(-v.X, -v.Y);
    public static Vec2 operator *(Vec2 v, float scalar) => new(v.X * scalar, v.Y * scalar);
    public static Vec2 operator *(float scalar, Vec2 v) => new(v.X * scalar, v.Y * scalar);
    public static Vec2 operator /(Vec2 v, float scalar) => new(v.X / scalar, v.Y / scalar);
}

/// <summary>
/// Positive pixel dimensions for a canvas or texture atlas.
/// </summary>
public readonly record struct CanvasSize
{
    public int Width
    {
        get;
        init => field = value > 0
            ? value
            : throw new ArgumentOutOfRangeException(nameof(Width), value, "Canvas width must be positive.");
    }

    public int Height
    {
        get;
        init => field = value > 0
            ? value
            : throw new ArgumentOutOfRangeException(nameof(Height), value, "Canvas height must be positive.");
    }

    public CanvasSize(int width, int height)
    {
        Width = width;
        Height = height;
    }

    public long PixelCount => (long)Width * Height;
}

/// <summary>
/// Rectangular sub-region inside a packed texture atlas.
/// </summary>
public readonly record struct AtlasRegion
{
    public int X
    {
        get;
        init => field = value >= 0
            ? value
            : throw new ArgumentOutOfRangeException(nameof(X), value, "Atlas region X must be non-negative.");
    }

    public int Y
    {
        get;
        init => field = value >= 0
            ? value
            : throw new ArgumentOutOfRangeException(nameof(Y), value, "Atlas region Y must be non-negative.");
    }

    public int Width
    {
        get;
        init => field = value >= 0
            ? value
            : throw new ArgumentOutOfRangeException(nameof(Width), value, "Atlas region width must be non-negative.");
    }

    public int Height
    {
        get;
        init => field = value >= 0
            ? value
            : throw new ArgumentOutOfRangeException(nameof(Height), value, "Atlas region height must be non-negative.");
    }

    public bool Rotated { get; init; }

    public AtlasRegion(int x, int y, int width, int height, bool rotated = false)
    {
        X = x;
        Y = y;
        Width = width;
        Height = height;
        Rotated = rotated;
    }
}

/// <summary>
/// Skinning influence binding a mesh vertex to a bone index with a clamped [0, 1] weight.
/// </summary>
public readonly record struct BoneWeight
{
    public int BoneIndex
    {
        get;
        init => field = value >= 0
            ? value
            : throw new ArgumentOutOfRangeException(nameof(BoneIndex), value, "Bone index must be non-negative.");
    }

    public float Weight
    {
        get;
        init => field = System.Math.Clamp(value, 0f, 1f);
    }

    public BoneWeight(int boneIndex, float weight)
    {
        BoneIndex = boneIndex;
        Weight = weight;
    }
}

/// <summary>
/// Axis-aligned pixel bounding box in source image space (top-left origin, +X right, +Y down).
/// </summary>
public readonly record struct PixelBbox(int X, int Y, int Width, int Height)
{
    public static PixelBbox Empty => new(0, 0, 0, 0);

    public bool IsEmpty => Width <= 0 || Height <= 0;
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public long Area => IsEmpty ? 0L : (long)Width * Height;
    public Vec2 Center => new(X + (Width * 0.5f), Y + (Height * 0.5f));

    public static PixelBbox FromMinMax(int minX, int minY, int maxXExclusive, int maxYExclusive)
    {
        if (maxXExclusive <= minX || maxYExclusive <= minY)
        {
            return Empty;
        }

        return new PixelBbox(minX, minY, maxXExclusive - minX, maxYExclusive - minY);
    }

    public PixelBbox Union(PixelBbox other)
    {
        if (IsEmpty)
        {
            return other;
        }

        if (other.IsEmpty)
        {
            return this;
        }

        int minX = System.Math.Min(X, other.X);
        int minY = System.Math.Min(Y, other.Y);
        int maxX = System.Math.Max(Right, other.Right);
        int maxY = System.Math.Max(Bottom, other.Bottom);
        return FromMinMax(minX, minY, maxX, maxY);
    }
}

/// <summary>
/// 2D affine TRS transform in EgoBone/Spine world space (+X right, +Y up, counter-clockwise degrees).
/// </summary>
public readonly record struct Transform2D(Vec2 Position, float RotationDegrees, Vec2 Scale)
{
    public static Transform2D Identity => new(Vec2.Zero, 0f, Vec2.One);

    /// <summary>
    /// Builds a row-vector SRT matrix: Scale * Rotation * Translation so that v' = v * M.
    /// </summary>
    public Matrix3x2 ToMatrix3x2()
    {
        float radians = RotationDegrees * (MathF.PI / 180f);
        Matrix3x2 scaleMatrix = Matrix3x2.CreateScale(Scale.X, Scale.Y);
        Matrix3x2 rotationMatrix = Matrix3x2.CreateRotation(radians);
        Matrix3x2 translationMatrix = Matrix3x2.CreateTranslation(Position.X, Position.Y);
        return scaleMatrix * rotationMatrix * translationMatrix;
    }

    /// <summary>
    /// Decomposes a row-vector affine Matrix3x2 (without shear) back into Position, RotationDegrees, and Scale.
    /// </summary>
    public static Transform2D FromMatrix3x2(Matrix3x2 matrix) => matrix.DecomposeTransform2D();
}
