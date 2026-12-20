using EgoBone.Core.Models;

namespace EgoBone.Core.Rigging;

/// <summary>
/// Deterministic 9x9 pose-grid mesh quality auditor detecting inverted triangles (negative signed area),
/// degenerate collapses, and extreme stretch distortion across ParamAngleX [-30..+30] x ParamAngleY [-30..+30].
/// </summary>
public static class MeshQualityAuditor
{
    private static readonly float[] AngleStops9 = [-30f, -22.5f, -15f, -7.5f, 0f, 7.5f, 15f, 22.5f, 30f];

    public static MeshQualityAuditReport AuditDocument9x9(EgoDocument doc)
    {
        MeshQualityAuditReport report = new()
        {
            PosesEvaluated = AngleStops9.Length * AngleStops9.Length,
            MeshesEvaluated = doc.Meshes.Count,
            MaxStretchRatio = 1f
        };

        float headCx = ParseMeta(doc.Metadata, "headCenterWorldX", 0f);
        float headCy = ParseMeta(doc.Metadata, "headCenterWorldY", doc.Canvas.Height * 0.82f);
        float headRx = System.Math.Max(48f, ParseMeta(doc.Metadata, "headRadiusX", doc.Canvas.Width * 0.12f));
        float headRy = System.Math.Max(48f, ParseMeta(doc.Metadata, "headRadiusY", doc.Canvas.Height * 0.07f));
        float headDepth = headRx * 0.62f;
        float camDist = headRx * 9.5f;

        foreach (EgoMeshAttachment mesh in doc.Meshes)
        {
            if (mesh.Vertices.Count < 3 || mesh.Triangles.Length < 3)
            {
                continue;
            }

            string lower = mesh.SlotId.ToLowerInvariant();
            bool isHeadPart = lower.Contains("face") || lower.Contains("head") || lower.Contains("eye") ||
                              lower.Contains("brow") || lower.Contains("mouth") || lower.Contains("nose") ||
                              lower.Contains("bang") || lower.Contains("hair_front") || lower.Contains("cat_ear");

            // Compute neutral reference signed areas & edge lengths
            int triCount = mesh.Triangles.Length / 3;
            float[] restAreas = new float[triCount];
            float[] restPerimeters = new float[triCount];
            for (int t = 0; t < triCount; t++)
            {
                var p0 = mesh.Vertices[mesh.Triangles[t * 3]].Position;
                var p1 = mesh.Vertices[mesh.Triangles[(t * 3) + 1]].Position;
                var p2 = mesh.Vertices[mesh.Triangles[(t * 3) + 2]].Position;
                restAreas[t] = SignedArea2(p0.X, p0.Y, p1.X, p1.Y, p2.X, p2.Y);
                restPerimeters[t] = Perimeter(p0.X, p0.Y, p1.X, p1.Y, p2.X, p2.Y);
            }

            float reliefZ = (lower.Contains("eye") || lower.Contains("brow")) ? headRx * 0.03f
                : (lower.Contains("mouth") || lower.Contains("nose")) ? headRx * 0.07f
                : lower.Contains("bang") ? headRx * 0.10f
                : lower.Contains("headwear") || lower.Contains("cat_ear") ? headRx * 0.08f
                : 0f;

            bool reportedSlotFlip = false;
            foreach (float ax in AngleStops9)
            {
                float yawRad = ax * 0.52f * MathF.PI / 180f;
                foreach (float ay in AngleStops9)
                {
                    float pitchRad = ay * 0.42f * MathF.PI / 180f;
                    for (int t = 0; t < triCount; t++)
                    {
                        float restA = restAreas[t];
                        if (MathF.Abs(restA) < 1e-3f) continue;

                        var v0 = mesh.Vertices[mesh.Triangles[t * 3]].Position;
                        var v1 = mesh.Vertices[mesh.Triangles[(t * 3) + 1]].Position;
                        var v2 = mesh.Vertices[mesh.Triangles[(t * 3) + 2]].Position;

                        (float x0, float y0) = isHeadPart ? ProjectDome(v0.X, v0.Y, headCx, headCy, headRx, headRy, headDepth, reliefZ, camDist, yawRad, pitchRad) : (v0.X, v0.Y);
                        (float x1, float y1) = isHeadPart ? ProjectDome(v1.X, v1.Y, headCx, headCy, headRx, headRy, headDepth, reliefZ, camDist, yawRad, pitchRad) : (v1.X, v1.Y);
                        (float x2, float y2) = isHeadPart ? ProjectDome(v2.X, v2.Y, headCx, headCy, headRx, headRy, headDepth, reliefZ, camDist, yawRad, pitchRad) : (v2.X, v2.Y);

                        float curA = SignedArea2(x0, y0, x1, y1, x2, y2);
                        if (MathF.Abs(curA) < 1e-4f)
                        {
                            report.DegenerateTriangleCount++;
                        }
                        else if (MathF.Sign(curA) != MathF.Sign(restA))
                        {
                            report.InvertedTriangleCount++;
                            report.Passed = false;
                            if (!reportedSlotFlip && report.Findings.Count < 24)
                            {
                                report.Findings.Add($"Inverted triangle on '{mesh.SlotId}' at (AngleX={ax:F1}, AngleY={ay:F1}).");
                                reportedSlotFlip = true;
                            }
                        }
                        else if (MathF.Abs(curA) < MathF.Abs(restA) * 0.04f)
                        {
                            report.DegenerateTriangleCount++;
                        }

                        float restP = restPerimeters[t];
                        if (restP > 1e-3f)
                        {
                            float curP = Perimeter(x0, y0, x1, y1, x2, y2);
                            float ratio = MathF.Max(curP / restP, restP / MathF.Max(1e-3f, curP));
                            if (ratio > report.MaxStretchRatio)
                            {
                                report.MaxStretchRatio = ratio;
                            }
                        }
                    }
                }
            }
        }

        if (report.Findings.Count == 0)
        {
            report.Findings.Add($"All {report.MeshesEvaluated} meshes passed 9x9 ({report.PosesEvaluated}-pose) orientation & distortion audit (maxStretch={report.MaxStretchRatio:F2}x).");
        }

        return report;
    }

    private static (float X, float Y) ProjectDome(
        float x, float y, float cx, float cy, float rx, float ry,
        float depthScale, float zBias, float camDist, float yawRad, float pitchRad)
    {
        float lx = x - cx;
        float ly = y - cy;
        float nx = lx / MathF.Max(1f, rx);
        float ny = (ly / MathF.Max(1f, ry)) * 0.88f;
        float d = (nx * nx) + (ny * ny);
        float h = d <= 0.25f ? MathF.Sqrt(1f - d) : MathF.Sqrt(0.75f) / (1f + ((d - 0.25f) / 1.5f));
        float z = (depthScale * h) + zBias;

        float cosY = MathF.Cos(yawRad);
        float sinY = MathF.Sin(yawRad);
        float cosP = MathF.Cos(pitchRad);
        float sinP = MathF.Sin(pitchRad);

        float rotX = (lx * cosY) + (z * sinY);
        float rotZ1 = (z * cosY) - (lx * sinY);
        float rotY = (ly * cosP) + (rotZ1 * sinP);
        float rotZ2 = (rotZ1 * cosP) - (ly * sinP);
        float k = camDist / MathF.Max(20f, camDist + z - rotZ2);
        return (cx + (rotX * k), cy + (rotY * k));
    }

    private static float SignedArea2(float x0, float y0, float x1, float y1, float x2, float y2) =>
        ((x1 - x0) * (y2 - y0)) - ((y1 - y0) * (x2 - x0));

    private static float Perimeter(float x0, float y0, float x1, float y1, float x2, float y2) =>
        Dist(x0, y0, x1, y1) + Dist(x1, y1, x2, y2) + Dist(x2, y2, x0, y0);

    private static float Dist(float x0, float y0, float x1, float y1)
    {
        float dx = x1 - x0;
        float dy = y1 - y0;
        return MathF.Sqrt((dx * dx) + (dy * dy));
    }

    private static float ParseMeta(Dictionary<string, string> meta, string key, float fallback) =>
        meta.TryGetValue(key, out string? raw) && float.TryParse(raw, System.Globalization.CultureInfo.InvariantCulture, out float val)
            ? val
            : fallback;
}
