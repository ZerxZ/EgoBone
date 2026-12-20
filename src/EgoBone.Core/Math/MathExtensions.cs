using System.Numerics;

namespace EgoBone.Core.Math;

/// <summary>
/// C# 14 extension blocks for System.Numerics.Matrix3x2, Vector2, and Vec2 following
/// .NET's row-vector right-multiplication convention (world = local * parentWorld).
/// </summary>
public static class MathExtensions
{
    extension(Matrix3x2 matrix)
    {
        /// <summary>
        /// Composes a child local matrix with its parent's world matrix using .NET row-vector
        /// right-multiplication: worldMatrix = localMatrix * parentWorldMatrix.
        /// </summary>
        public Matrix3x2 ComposeChildWorld(Matrix3x2 parentWorld) => matrix * parentWorld;

        /// <summary>
        /// Computes a parent-relative local matrix from this bone's world matrix and its parent's world matrix:
        /// localMatrix = boneWorldMatrix * Invert(parentWorldMatrix).
        /// </summary>
        public Matrix3x2 ToLocalRelativeTo(Matrix3x2 parentWorld)
        {
            if (!Matrix3x2.Invert(parentWorld, out Matrix3x2 invParentWorld))
            {
                throw new InvalidOperationException("Parent world matrix is singular and cannot be inverted.");
            }

            return matrix * invParentWorld;
        }

        /// <summary>
        /// Transforms a Vec2 point by this row-vector Matrix3x2.
        /// </summary>
        public Vec2 TransformVec2(Vec2 point)
        {
            Vector2 transformed = Vector2.Transform(point.ToVector2(), matrix);
            return Vec2.FromVector2(transformed);
        }

        /// <summary>
        /// Decomposes an SRT row-vector Matrix3x2 into translation, rotation (degrees), and scale.
        /// Preserves negative Y scale when the determinant is negative.
        /// </summary>
        public Transform2D DecomposeTransform2D()
        {
            Vec2 translation = new(matrix.M31, matrix.M32);

            float sx = MathF.Sqrt((matrix.M11 * matrix.M11) + (matrix.M12 * matrix.M12));
            float sy = MathF.Sqrt((matrix.M21 * matrix.M21) + (matrix.M22 * matrix.M22));

            float det = (matrix.M11 * matrix.M22) - (matrix.M12 * matrix.M21);
            if (det < 0f)
            {
                sy = -sy;
            }

            float rotationRadians = sx > 1e-6f
                ? MathF.Atan2(matrix.M12, matrix.M11)
                : 0f;
            float rotationDegrees = rotationRadians * (180f / MathF.PI);

            return new Transform2D(translation, rotationDegrees, new Vec2(sx, sy));
        }

        /// <summary>
        /// Checks whether two matrices match within an absolute element-wise epsilon.
        /// </summary>
        public bool ApproximatelyEquals(Matrix3x2 other, float epsilon = 1e-4f) =>
            MathF.Abs(matrix.M11 - other.M11) <= epsilon &&
            MathF.Abs(matrix.M12 - other.M12) <= epsilon &&
            MathF.Abs(matrix.M21 - other.M21) <= epsilon &&
            MathF.Abs(matrix.M22 - other.M22) <= epsilon &&
            MathF.Abs(matrix.M31 - other.M31) <= epsilon &&
            MathF.Abs(matrix.M32 - other.M32) <= epsilon;
    }

    extension(Vec2 point)
    {
        /// <summary>
        /// Converts top-left image space (+X right, +Y down) into EgoBone/Spine world space (+X right, +Y up).
        /// </summary>
        public Vec2 ImageToEgoWorld(Vec2 originImagePx) =>
            new(point.X - originImagePx.X, originImagePx.Y - point.Y);

        /// <summary>
        /// Converts EgoBone/Spine world space (+X right, +Y up) back into top-left image space (+X right, +Y down).
        /// </summary>
        public Vec2 EgoWorldToImage(Vec2 originImagePx) =>
            new(point.X + originImagePx.X, originImagePx.Y - point.Y);

        /// <summary>
        /// Converts EgoBone world coordinates (+Y up) to Godot 2D coordinates (+Y down).
        /// </summary>
        public Vec2 EgoWorldToGodot2D() => new(point.X, -point.Y);

        /// <summary>
        /// Converts Godot 2D coordinates (+Y down) back to EgoBone world coordinates (+Y up).
        /// </summary>
        public Vec2 Godot2DToEgoWorld() => new(point.X, -point.Y);
    }

    extension(Vector2 vector)
    {
        public Vec2 ToVec2() => new(vector.X, vector.Y);

        public Vector2 ImageToEgoWorld(Vector2 originImagePx) =>
            new(vector.X - originImagePx.X, originImagePx.Y - vector.Y);

        public Vector2 EgoWorldToImage(Vector2 originImagePx) =>
            new(vector.X + originImagePx.X, originImagePx.Y - vector.Y);
    }
}
