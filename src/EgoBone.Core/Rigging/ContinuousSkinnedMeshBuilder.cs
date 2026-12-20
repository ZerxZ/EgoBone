using System.Numerics;
using EgoBone.Core.Intake;
using EgoBone.Core.Math;
using EgoBone.Core.Models;
using SkiaSharp;

namespace EgoBone.Core.Rigging;

/// <summary>
/// Builds a dense, alpha-trimmed, multi-bone smooth-skinned continuous mesh directly from
/// 00_source_clean.png (zero seams, zero ghosting, zero extra image-generation calls) using
/// capsule-segment distance falloff weights for Linear Blend Skinning (LBS).
/// </summary>
public static class ContinuousSkinnedMeshBuilder
{
    public static EgoMeshAttachment BuildFromCleanBitmap(
        SKBitmap cleanBitmap,
        string meshName,
        string slotId,
        AtlasRegion atlasRegion,
        CanvasSize atlasSize,
        Vec2 rootOriginImagePx,
        CharacterFramingMode framing,
        IReadOnlyList<EgoBoneNode> bones,
        int cellSizePx = 28)
    {
        int imgW = cleanBitmap.Width;
        int imgH = cleanBitmap.Height;
        PixelBbox bounds = SourceIntakeAnalyzer.ComputeSilhouetteMetrics(cleanBitmap, out _, out _);
        if (bounds.IsEmpty)
        {
            return new EgoMeshAttachment { Name = meshName, SlotId = slotId, Region = atlasRegion };
        }

        int cols = System.Math.Clamp((int)MathF.Ceiling(bounds.Width / (float)cellSizePx), 12, 56);
        int rows = System.Math.Clamp((int)MathF.Ceiling(bounds.Height / (float)cellSizePx), 16, 76);

        ReadOnlySpan<byte> pixels = SourceIntakeAnalyzer.GetPixelSpan(cleanBitmap);

        // Compute bone world segments in EgoBone world space for smooth capsule LBS weights
        Dictionary<string, Matrix3x2> worlds = RigKinematics.ComputeWorldMatrices(bones);
        (int BoneIndex, Vec2 Start, Vec2 End, float Radius, string Role)[] capsules = BuildBoneCapsules(bones, worlds, bounds);

        bool allowBottomPinning = framing is CharacterFramingMode.CowboyShot or CharacterFramingMode.UpperBodyBust;

        // First mark which grid cells overlap opaque character pixels (with 1-cell padding for anti-aliased outlines)
        bool[,] cellOpaque = new bool[rows, cols];
        float stepX = bounds.Width / (float)cols;
        float stepY = bounds.Height / (float)rows;

        for (int r = 0; r < rows; r++)
        {
            int py0 = System.Math.Clamp(bounds.Y + (int)MathF.Floor(r * stepY) - 2, 0, imgH - 1);
            int py1 = System.Math.Clamp(bounds.Y + (int)MathF.Ceiling((r + 1) * stepY) + 2, 0, imgH - 1);
            for (int c = 0; c < cols; c++)
            {
                int px0 = System.Math.Clamp(bounds.X + (int)MathF.Floor(c * stepX) - 2, 0, imgW - 1);
                int px1 = System.Math.Clamp(bounds.X + (int)MathF.Ceiling((c + 1) * stepX) + 2, 0, imgW - 1);

                bool hasOpaque = false;
                for (int y = py0; y <= py1 && !hasOpaque; y += 2)
                {
                    int rowBase = y * imgW * 4;
                    for (int x = px0; x <= px1; x += 2)
                    {
                        if (pixels[rowBase + (x * 4) + 3] > 6)
                        {
                            hasOpaque = true;
                            break;
                        }
                    }
                }

                cellOpaque[r, c] = hasOpaque;
            }
        }

        // Emit only vertices belonging to active cells so mesh fits the character silhouette tightly
        int[,] vertexIndexMap = new int[rows + 1, cols + 1];
        for (int r = 0; r <= rows; r++)
        {
            for (int c = 0; c <= cols; c++)
            {
                vertexIndexMap[r, c] = -1;
            }
        }

        List<EgoMeshVertex> vertices = [];
        List<int> triangles = [];
        bool anyPinned = false;

        int GetOrCreateVertex(int r, int c)
        {
            int existing = vertexIndexMap[r, c];
            if (existing >= 0)
            {
                return existing;
            }

            float tx = c / (float)cols;
            float ty = r / (float)rows;
            float imgX = bounds.X + (bounds.Width * tx);
            float imgY = bounds.Y + (bounds.Height * ty);

            Vec2 worldPos = new Vec2(imgX, imgY).ImageToEgoWorld(rootOriginImagePx);
            float atlasU = (atlasRegion.X + (atlasRegion.Width * tx)) / atlasSize.Width;
            float atlasV = (atlasRegion.Y + (atlasRegion.Height * ty)) / atlasSize.Height;

            bool pinned = allowBottomPinning && (imgH - imgY) <= 3f;
            if (pinned)
            {
                anyPinned = true;
            }

            BoneWeight[] weights = ComputeSmoothCapsuleWeights(worldPos, capsules);
            int idx = vertices.Count;
            vertices.Add(new EgoMeshVertex(
                worldPos,
                new Vec2(atlasU, atlasV),
                weights,
                pinned,
                pinned ? 0f : 1f));
            vertexIndexMap[r, c] = idx;
            return idx;
        }

        for (int r = 0; r < rows; r++)
        {
            for (int c = 0; c < cols; c++)
            {
                if (!cellOpaque[r, c])
                {
                    continue;
                }

                int v00 = GetOrCreateVertex(r, c);
                int v10 = GetOrCreateVertex(r, c + 1);
                int v01 = GetOrCreateVertex(r + 1, c);
                int v11 = GetOrCreateVertex(r + 1, c + 1);

                // Two triangles per active quad
                triangles.Add(v00);
                triangles.Add(v10);
                triangles.Add(v11);

                triangles.Add(v00);
                triangles.Add(v11);
                triangles.Add(v01);
            }
        }

        return new EgoMeshAttachment
        {
            Name = meshName,
            SlotId = slotId,
            Region = atlasRegion,
            Vertices = vertices,
            Triangles = [.. triangles],
            HasBottomEdgePinning = anyPinned,
            ParallaxDepth = 0.5f
        };
    }

    private static (int BoneIndex, Vec2 Start, Vec2 End, float Radius, string Role)[] BuildBoneCapsules(
        IReadOnlyList<EgoBoneNode> bones,
        Dictionary<string, Matrix3x2> worlds,
        PixelBbox bounds)
    {
        float charH = System.Math.Max(100f, bounds.Height);
        List<(int, Vec2, Vec2, float, string)> list = [];

        for (int i = 0; i < bones.Count; i++)
        {
            EgoBoneNode bone = bones[i];
            if (bone.Role == "root")
            {
                continue;
            }

            Matrix3x2 world = worlds[bone.Id];
            Vec2 start = new(world.M31, world.M32);

            // Derive anatomical end point along bone direction (or upward for spine/neck/head)
            float len = bone.Length > 1f ? bone.Length : charH * 0.08f;
            Vec2 dir = bone.Role switch
            {
                "hips" or "body" or "neck" or "head" => new Vec2(0f, 1f),
                _ => new Vec2(
                    MathF.Cos(MathF.Atan2(world.M12, world.M11)),
                    MathF.Sin(MathF.Atan2(world.M12, world.M11)))
            };

            Vec2 end = start + (dir * len);
            float radius = bone.Role switch
            {
                "head" => charH * 0.12f,
                "body" or "hips" => charH * 0.13f,
                "hair" => charH * 0.16f,
                "arm_l" or "arm_r" => charH * 0.08f,
                "leg_l" or "leg_r" or "shin_l" or "shin_r" => charH * 0.085f,
                _ => charH * 0.09f
            };

            list.Add((i, start, end, radius, bone.Role));
        }

        return [.. list];
    }

    private static BoneWeight[] ComputeSmoothCapsuleWeights(
        Vec2 point,
        (int BoneIndex, Vec2 Start, Vec2 End, float Radius, string Role)[] capsules)
    {
        Span<(int Index, float Score)> top = stackalloc (int, float)[4];
        int count = 0;

        for (int i = 0; i < capsules.Length; i++)
        {
            var cap = capsules[i];
            float d = DistancePointToSegment(point, cap.Start, cap.End);
            float sigma = System.Math.Max(20f, cap.Radius);
            float score = MathF.Exp(-((d * d) / (2f * sigma * sigma)));

            if (score < 1e-4f)
            {
                continue;
            }

            // Keep top 4 strongest bone influences
            if (count < 4)
            {
                top[count++] = (cap.BoneIndex, score);
            }
            else
            {
                int minIdx = 0;
                for (int k = 1; k < 4; k++)
                {
                    if (top[k].Score < top[minIdx].Score) minIdx = k;
                }

                if (score > top[minIdx].Score)
                {
                    top[minIdx] = (cap.BoneIndex, score);
                }
            }
        }

        if (count == 0)
        {
            return [new BoneWeight(0, 1f)];
        }

        float sum = 0f;
        for (int k = 0; k < count; k++)
        {
            sum += top[k].Score;
        }

        BoneWeight[] result = new BoneWeight[count];
        for (int k = 0; k < count; k++)
        {
            result[k] = new BoneWeight(top[k].Index, top[k].Score / sum);
        }

        return result;
    }

    private static float DistancePointToSegment(Vec2 p, Vec2 a, Vec2 b)
    {
        Vec2 ab = b - a;
        float lenSq = ab.LengthSquared;
        if (lenSq < 1e-5f)
        {
            return Vec2.Distance(p, a);
        }

        float t = System.Math.Clamp(Vec2.Dot(p - a, ab) / lenSq, 0f, 1f);
        Vec2 proj = a + (ab * t);
        return Vec2.Distance(p, proj);
    }
}
