using DelaunatorSharp;
using EgoBone.Core.Math;
using EgoBone.Core.Models;

namespace EgoBone.Core.Rigging;

/// <summary>
/// Procedural 2D triangulated mesh builder using Delaunator with adaptive BottomEdgePinned
/// protection for CowboyShot and UpperBodyBust characters.
/// </summary>
public static class MeshBuilder
{
    private sealed class DelaunayPoint(double x, double y) : IPoint
    {
        public double X { get; set; } = x;
        public double Y { get; set; } = y;
    }

    /// <summary>
    /// Generates a triangulated mesh covering a layer bounding box in EgoBone world space.
    /// Automatically marks vertices touching the bottom canvas edge as BottomEdgePinned when
    /// framing is CowboyShot or UpperBodyBust so 2.5D parallax never exposes a floating cut edge.
    /// </summary>
    public static EgoMeshAttachment BuildGridTriangulatedMesh(
        string meshName,
        string slotId,
        PixelBbox layerBoundsPx,
        AtlasRegion atlasRegion,
        CanvasSize atlasSize,
        CanvasSize sourceCanvas,
        Vec2 rootOriginImagePx,
        CharacterFramingMode framing,
        int primaryBoneIndex,
        int gridColumns = 4,
        int gridRows = 4,
        float parallaxDepth = 0f,
        int bottomPinTolerancePx = 2)
    {
        int cols = System.Math.Max(1, gridColumns);
        int rows = System.Math.Max(1, gridRows);

        bool allowBottomPinning = framing is CharacterFramingMode.CowboyShot or CharacterFramingMode.UpperBodyBust;

        List<EgoMeshVertex> vertices = new((cols + 1) * (rows + 1));
        List<IPoint> delaunayPoints = new((cols + 1) * (rows + 1));
        bool anyPinned = false;

        for (int r = 0; r <= rows; r++)
        {
            float ty = r / (float)rows;
            float imgY = layerBoundsPx.Y + (layerBoundsPx.Height * ty);
            float atlasV = (atlasRegion.Y + (atlasRegion.Height * ty)) / atlasSize.Height;

            for (int c = 0; c <= cols; c++)
            {
                float tx = c / (float)cols;
                float imgX = layerBoundsPx.X + (layerBoundsPx.Width * tx);
                float atlasU = (atlasRegion.X + (atlasRegion.Width * tx)) / atlasSize.Width;

                Vec2 worldPos = new Vec2(imgX, imgY).ImageToEgoWorld(rootOriginImagePx);
                bool pinned = allowBottomPinning && (sourceCanvas.Height - imgY) <= bottomPinTolerancePx;
                if (pinned)
                {
                    anyPinned = true;
                }

                float parallaxFactor = pinned ? 0f : 1f;
                vertices.Add(new EgoMeshVertex(
                    worldPos,
                    new Vec2(atlasU, atlasV),
                    [new BoneWeight(primaryBoneIndex, 1f)],
                    pinned,
                    parallaxFactor));
                delaunayPoints.Add(new DelaunayPoint(worldPos.X, worldPos.Y));
            }
        }

        int[] triangles = TriangulatePoints(delaunayPoints);

        return new EgoMeshAttachment
        {
            Name = meshName,
            SlotId = slotId,
            Region = atlasRegion,
            Vertices = vertices,
            Triangles = triangles,
            HasBottomEdgePinning = anyPinned,
            ParallaxDepth = parallaxDepth
        };
    }

    /// <summary>
    /// Triangulates an arbitrary 2D point cloud using DelaunatorSharp.
    /// </summary>
    public static int[] Triangulate(IReadOnlyList<Vec2> points)
    {
        if (points.Count < 3)
        {
            return [];
        }

        IPoint[] input = new IPoint[points.Count];
        for (int i = 0; i < points.Count; i++)
        {
            input[i] = new DelaunayPoint(points[i].X, points[i].Y);
        }

        return TriangulatePoints(input);
    }

    private static int[] TriangulatePoints(IReadOnlyList<IPoint> points)
    {
        if (points.Count < 3)
        {
            return [];
        }

        IPoint[] arr = points is IPoint[] direct ? direct : [.. points];
        Delaunator delaunator = new(arr);
        return delaunator.Triangles is { Length: > 0 } tris ? tris : [];
    }
}
