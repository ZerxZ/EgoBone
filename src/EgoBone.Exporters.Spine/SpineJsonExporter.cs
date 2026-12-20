using System.Buffers;
using System.Text;
using System.Text.Json;
using EgoBone.Core.Intake;
using EgoBone.Core.Math;
using EgoBone.Core.Models;
using EgoBone.Core.Pipeline;
using EgoBone.Core.Workspace;
using SkiaSharp;

namespace EgoBone.Exporters.Spine;

public sealed record SpineExportResult(
    SpineDialect Dialect,
    string JsonPath,
    string AtlasPath,
    string AtlasImagePath,
    int BoneCount,
    int SlotCount,
    int PhysicsConstraintCount);

/// <summary>
/// Clean-room zero-reflection Utf8JsonWriter exporter targeting Spine 3.8, 4.1, 4.2, and 4.3 schemas.
/// </summary>
public static class SpineJsonExporter
{
    public static byte[] SerializeToUtf8Bytes(EgoDocument document, SpineDialect dialect, bool indented = true)
    {
        ArgumentNullException.ThrowIfNull(document);

        ArrayBufferWriter<byte> buffer = new();
        using Utf8JsonWriter writer = new(buffer, new JsonWriterOptions { Indented = indented });
        WriteDocument(writer, document, dialect);
        writer.Flush();
        return buffer.WrittenSpan.ToArray();
    }

    public static string SerializeToString(EgoDocument document, SpineDialect dialect, bool indented = true) =>
        Encoding.UTF8.GetString(SerializeToUtf8Bytes(document, dialect, indented));

    public static SpineExportResult ExportTaskDirectory(
        string taskDirectory,
        SpineDialect dialect,
        string outputDirectory)
    {
        EgoDocument doc = RigPipelineService.LoadDocument(taskDirectory);
        Directory.CreateDirectory(outputDirectory);

        string verifiedDir = Path.Combine(taskDirectory, "verified_layers");
        string rawDir = Path.Combine(taskDirectory, "raw_layers");
        string sourceDir = Directory.Exists(verifiedDir) && Directory.GetFiles(verifiedDir, "*.png").Length > 0
            ? verifiedDir
            : rawDir;

        Dictionary<string, string> pngBySlot = new(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(sourceDir))
        {
            foreach (string file in Directory.GetFiles(sourceDir, "*.png"))
            {
                string slotKey = StripNumericPrefix(Path.GetFileNameWithoutExtension(file));
                pngBySlot[slotKey] = file;
            }
        }

        List<AtlasSourceSprite> sprites = [];
        try
        {
            foreach (EgoMeshAttachment mesh in doc.Meshes)
            {
                if (!pngBySlot.TryGetValue(mesh.SlotId, out string? pngPath))
                {
                    continue;
                }

                using SKBitmap full = SourceIntakeAnalyzer.DecodeAsRgba8888(pngPath);
                PixelBbox bounds = SourceIntakeAnalyzer.ComputeSilhouetteMetrics(full, out _, out _);
                if (bounds.IsEmpty)
                {
                    continue;
                }

                SKBitmap cropped = CropBitmap(full, bounds);
                sprites.Add(new AtlasSourceSprite(mesh.Name, bounds, cropped));
            }

            PackedAtlasResult packed = MaxRectsAtlasPacker.Pack(sprites, format: "png");

            string baseName = string.IsNullOrWhiteSpace(doc.Name) ? "character" : doc.Name;
            string atlasImageFileName = $"{baseName}.png";
            string atlasImagePath = Path.Combine(outputDirectory, atlasImageFileName);
            string atlasPath = Path.Combine(outputDirectory, $"{baseName}.atlas");
            string jsonPath = Path.Combine(outputDirectory, $"{baseName}.json");

            File.WriteAllBytes(atlasImagePath, packed.EncodedBytes);
            string atlasText = WriteSpineAtlasText(atlasImageFileName, packed.AtlasSize, packed.Regions, dialect);
            File.WriteAllText(atlasPath, atlasText, Encoding.UTF8);

            // Remap UV copy for Spine JSON output without mutating caller's atlas format
            doc.AtlasSize = packed.AtlasSize;
            foreach (EgoMeshAttachment mesh in doc.Meshes)
            {
                if (packed.Regions.TryGetValue(mesh.Name, out AtlasRegion region))
                {
                    mesh.Region = region;
                }
            }

            byte[] jsonBytes = SerializeToUtf8Bytes(doc, dialect, indented: true);
            File.WriteAllBytes(jsonPath, jsonBytes);

            return new SpineExportResult(
                dialect,
                Path.GetFullPath(jsonPath),
                Path.GetFullPath(atlasPath),
                Path.GetFullPath(atlasImagePath),
                doc.Bones.Count,
                doc.Slots.Count,
                dialect is SpineDialect.V4_2 or SpineDialect.V4_3 ? doc.Springs.Count : 0);
        }
        finally
        {
            foreach (AtlasSourceSprite s in sprites)
            {
                s.CroppedBitmap.Dispose();
            }
        }
    }

    public static string WriteSpineAtlasText(
        string pageImageFileName,
        CanvasSize atlasSize,
        IReadOnlyDictionary<string, AtlasRegion> regions,
        SpineDialect dialect)
    {
        StringBuilder sb = new();
        sb.AppendLine();
        sb.AppendLine(pageImageFileName);
        sb.AppendLine($"size: {atlasSize.Width}, {atlasSize.Height}");
        sb.AppendLine("format: RGBA8888");
        sb.AppendLine("filter: Linear, Linear");
        sb.AppendLine("repeat: none");

        foreach ((string regionName, AtlasRegion r) in regions.OrderBy(static kv => kv.Key, StringComparer.Ordinal))
        {
            sb.AppendLine(regionName);
            if (dialect == SpineDialect.V3_8)
            {
                sb.AppendLine($"  rotate: {(r.Rotated ? "true" : "false")}");
                sb.AppendLine($"  xy: {r.X}, {r.Y}");
                sb.AppendLine($"  size: {r.Width}, {r.Height}");
                sb.AppendLine($"  orig: {r.Width}, {r.Height}");
                sb.AppendLine("  offset: 0, 0");
                sb.AppendLine("  index: -1");
            }
            else
            {
                sb.AppendLine($"  bounds: {r.X}, {r.Y}, {r.Width}, {r.Height}");
                if (r.Rotated)
                {
                    sb.AppendLine("  rotate: 90");
                }
            }
        }

        return sb.ToString();
    }

    private static void WriteDocument(Utf8JsonWriter w, EgoDocument doc, SpineDialect dialect)
    {
        w.WriteStartObject();

        // 1. skeleton header
        w.WriteStartObject("skeleton");
        w.WriteString("hash", ComputeSkeletonHash(doc));
        w.WriteString("spine", dialect.ToVersionString());
        w.WriteNumber("x", -doc.RootOriginImagePx.X);
        w.WriteNumber("y", doc.RootOriginImagePx.Y - doc.Canvas.Height);
        w.WriteNumber("width", doc.Canvas.Width);
        w.WriteNumber("height", doc.Canvas.Height);
        w.WriteString("images", "./images/");
        w.WriteString("audio", "");
        w.WriteEndObject();

        // 2. bones
        w.WriteStartArray("bones");
        foreach (EgoBoneNode bone in doc.Bones)
        {
            w.WriteStartObject();
            w.WriteString("name", bone.Id);
            if (!string.IsNullOrEmpty(bone.ParentId))
            {
                w.WriteString("parent", bone.ParentId);
            }

            if (bone.Length > 0f)
            {
                w.WriteNumber("length", Round2(bone.Length));
            }

            Transform2D tr = bone.LocalTransform;
            if (MathF.Abs(tr.Position.X) > 1e-4f) w.WriteNumber("x", Round2(tr.Position.X));
            if (MathF.Abs(tr.Position.Y) > 1e-4f) w.WriteNumber("y", Round2(tr.Position.Y));
            if (MathF.Abs(tr.RotationDegrees) > 1e-4f) w.WriteNumber("rotation", Round2(tr.RotationDegrees));
            if (MathF.Abs(tr.Scale.X - 1f) > 1e-4f) w.WriteNumber("scaleX", Round3(tr.Scale.X));
            if (MathF.Abs(tr.Scale.Y - 1f) > 1e-4f) w.WriteNumber("scaleY", Round3(tr.Scale.Y));
            w.WriteEndObject();
        }
        w.WriteEndArray();

        // 3. slots (ordered by ZOrder)
        w.WriteStartArray("slots");
        foreach (EgoSlot slot in doc.Slots.OrderBy(static s => s.ZOrder))
        {
            w.WriteStartObject();
            w.WriteString("name", slot.Id);
            w.WriteString("bone", slot.BoneId);
            if (!string.Equals(slot.ColorHex, "FFFFFFFF", StringComparison.OrdinalIgnoreCase))
            {
                w.WriteString("color", slot.ColorHex.ToLowerInvariant());
            }

            if (!string.IsNullOrEmpty(slot.AttachmentName))
            {
                w.WriteString("attachment", slot.AttachmentName);
            }

            if (slot.BlendMode != EgoBlendMode.Normal)
            {
                w.WriteString("blend", slot.BlendMode.ToString().ToLowerInvariant());
            }

            w.WriteEndObject();
        }
        w.WriteEndArray();

        // 4. Physics / unified constraints per dialect version:
        //    - 3.8 & 4.1: no native physics block
        //    - 4.2: top-level "physics": [...] array with "order"
        //    - 4.3: unified ordered "constraints": [{ "type": "physics", ... }] array
        if (dialect == SpineDialect.V4_2 && doc.Springs.Count > 0)
        {
            w.WriteStartArray("physics");
            int order = 0;
            foreach (EgoSpringChain spring in doc.Springs)
            {
                string targetBone = spring.BoneIds.Count > 0 ? spring.BoneIds[^1] : "root";
                w.WriteStartObject();
                w.WriteString("name", spring.Id);
                w.WriteNumber("order", order++);
                w.WriteString("bone", targetBone);
                w.WriteNumber("x", 0.5f);
                w.WriteNumber("y", 0.5f);
                w.WriteNumber("rotate", 1.0f);
                w.WriteNumber("scaleX", 0f);
                w.WriteNumber("shearX", 0f);
                w.WriteNumber("limit", Round2(spring.MaxAngleDegrees * 100f));
                w.WriteNumber("fps", 60);
                w.WriteNumber("inertia", Round3(spring.Inertia));
                w.WriteNumber("strength", Round2(spring.Stiffness * 10f));
                w.WriteNumber("damping", Round3(spring.Damping));
                w.WriteNumber("massInverse", 1.0f);
                w.WriteNumber("wind", Round3(spring.WindScale));
                w.WriteNumber("gravity", Round3(spring.Gravity));
                w.WriteNumber("mix", 1.0f);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        else if (dialect == SpineDialect.V4_3 && doc.Springs.Count > 0)
        {
            w.WriteStartArray("constraints");
            foreach (EgoSpringChain spring in doc.Springs)
            {
                string targetBone = spring.BoneIds.Count > 0 ? spring.BoneIds[^1] : "root";
                w.WriteStartObject();
                w.WriteString("name", spring.Id);
                w.WriteString("type", "physics");
                w.WriteString("bone", targetBone);
                w.WriteNumber("x", 0.5f);
                w.WriteNumber("y", 0.5f);
                w.WriteNumber("rotate", 1.0f);
                w.WriteNumber("scaleX", 0f);
                w.WriteNumber("shearX", 0f);
                w.WriteNumber("limit", Round2(spring.MaxAngleDegrees * 100f));
                w.WriteNumber("fps", 60);
                w.WriteNumber("inertia", Round3(spring.Inertia));
                w.WriteNumber("strength", Round2(spring.Stiffness * 10f));
                w.WriteNumber("damping", Round3(spring.Damping));
                w.WriteNumber("massInverse", 1.0f);
                w.WriteNumber("wind", Round3(spring.WindScale));
                w.WriteNumber("gravity", Round3(spring.Gravity));
                w.WriteNumber("mix", 1.0f);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }

        // 5. skins (default skin with mesh attachments)
        w.WriteStartArray("skins");
        w.WriteStartObject();
        w.WriteString("name", "default");
        w.WriteStartObject("attachments");

        foreach (IGrouping<string, EgoMeshAttachment> bySlot in doc.Meshes.GroupBy(static m => m.SlotId, StringComparer.Ordinal))
        {
            w.WriteStartObject(bySlot.Key);
            foreach (EgoMeshAttachment mesh in bySlot)
            {
                w.WriteStartObject(mesh.Name);
                w.WriteString("type", "mesh");

                w.WriteStartArray("uvs");
                foreach (EgoMeshVertex v in mesh.Vertices)
                {
                    w.WriteNumberValue(Round5(v.Uv.X));
                    w.WriteNumberValue(Round5(v.Uv.Y));
                }
                w.WriteEndArray();

                w.WriteStartArray("triangles");
                foreach (int triIdx in mesh.Triangles)
                {
                    w.WriteNumberValue(triIdx);
                }
                w.WriteEndArray();

                w.WriteStartArray("vertices");
                foreach (EgoMeshVertex v in mesh.Vertices)
                {
                    w.WriteNumberValue(Round2(v.Position.X));
                    w.WriteNumberValue(Round2(v.Position.Y));
                }
                w.WriteEndArray();

                w.WriteNumber("hull", mesh.Vertices.Count);
                w.WriteNumber("width", mesh.Region.Width);
                w.WriteNumber("height", mesh.Region.Height);
                w.WriteEndObject();
            }
            w.WriteEndObject();
        }

        w.WriteEndObject(); // attachments
        w.WriteEndObject(); // default skin
        w.WriteEndArray();  // skins

        // 6. animations (dialect-accurate rotate keyframe keys & Bezier curve formats)
        w.WriteStartObject("animations");
        foreach (EgoAnimation anim in doc.Animations)
        {
            w.WriteStartObject(anim.Name);
            w.WriteStartObject("bones");

            foreach (IGrouping<string, EgoTimeline> byBone in anim.Timelines
                .Where(static t => t.TargetType is EgoTimelineTarget.Rotate or EgoTimelineTarget.Translate or EgoTimelineTarget.Scale)
                .GroupBy(static t => t.TargetId, StringComparer.Ordinal))
            {
                w.WriteStartObject(byBone.Key);

                foreach (EgoTimeline timeline in byBone)
                {
                    string propName = timeline.TargetType switch
                    {
                        EgoTimelineTarget.Rotate => "rotate",
                        EgoTimelineTarget.Translate => "translate",
                        EgoTimelineTarget.Scale => "scale",
                        _ => "rotate"
                    };

                    w.WriteStartArray(propName);
                    foreach (EgoKeyframe kf in timeline.Keyframes)
                    {
                        w.WriteStartObject();
                        if (kf.TimeSeconds > 0f)
                        {
                            w.WriteNumber("time", Round4(kf.TimeSeconds));
                        }

                        if (timeline.TargetType == EgoTimelineTarget.Rotate)
                        {
                            // Spine 3.8 uses "angle"; Spine 4.1 / 4.2 / 4.3 use "value"
                            string rotateKey = dialect == SpineDialect.V3_8 ? "angle" : "value";
                            w.WriteNumber(rotateKey, Round3(kf.ValueX));
                        }
                        else
                        {
                            w.WriteNumber("x", Round3(kf.ValueX));
                            w.WriteNumber("y", Round3(kf.ValueY));
                        }

                        WriteCurve(w, kf, dialect);
                        w.WriteEndObject();
                    }
                    w.WriteEndArray();
                }

                w.WriteEndObject();
            }

            w.WriteEndObject(); // bones
            w.WriteEndObject(); // anim
        }
        w.WriteEndObject(); // animations

        w.WriteEndObject(); // root
    }

    private static void WriteCurve(Utf8JsonWriter w, EgoKeyframe kf, SpineDialect dialect)
    {
        if (kf.Curve == EgoCurveType.Stepped)
        {
            w.WriteString("curve", "stepped");
            return;
        }

        if (kf.Curve != EgoCurveType.Bezier || kf.BezierHandles is not { Length: 4 } h)
        {
            return;
        }

        if (dialect == SpineDialect.V3_8)
        {
            // Spine 3.8.99: scalar "curve" (cx1) + "c2" (cy1), "c3" (cx2), "c4" (cy2)
            w.WriteNumber("curve", Round4(h[0]));
            w.WriteNumber("c2", Round4(h[1]));
            w.WriteNumber("c3", Round4(h[2]));
            w.WriteNumber("c4", Round4(h[3]));
        }
        else
        {
            // Spine 4.1 / 4.2 / 4.3: 4-float array "curve": [cx1, cy1, cx2, cy2]
            w.WriteStartArray("curve");
            w.WriteNumberValue(Round4(h[0]));
            w.WriteNumberValue(Round4(h[1]));
            w.WriteNumberValue(Round4(h[2]));
            w.WriteNumberValue(Round4(h[3]));
            w.WriteEndArray();
        }
    }

    private static string ComputeSkeletonHash(EgoDocument doc)
    {
        string seed = $"{doc.Name}:{doc.Canvas.Width}x{doc.Canvas.Height}:{doc.Bones.Count}:{doc.Slots.Count}";
        uint crc = EgoBone.Core.Container.EboneContainer.ComputeCrc32(Encoding.UTF8.GetBytes(seed));
        return crc.ToString("x8");
    }

    private static SKBitmap CropBitmap(SKBitmap source, PixelBbox bounds)
    {
        SKBitmap cropped = new(new SKImageInfo(bounds.Width, bounds.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        ReadOnlySpan<byte> src = SourceIntakeAnalyzer.GetPixelSpan(source);
        Span<byte> dst = SourceIntakeAnalyzer.GetPixelSpan(cropped);
        int srcW = source.Width;
        int rowBytes = bounds.Width * 4;
        for (int y = 0; y < bounds.Height; y++)
        {
            int srcOffset = ((bounds.Y + y) * srcW + bounds.X) * 4;
            int dstOffset = y * rowBytes;
            src.Slice(srcOffset, rowBytes).CopyTo(dst.Slice(dstOffset, rowBytes));
        }

        return cropped;
    }

    private static string StripNumericPrefix(string stem)
    {
        int underscore = stem.IndexOf('_');
        return underscore > 0 && stem[..underscore].All(char.IsDigit) ? stem[(underscore + 1)..] : stem;
    }

    private static float Round2(float v) => MathF.Round(v, 2);
    private static float Round3(float v) => MathF.Round(v, 3);
    private static float Round4(float v) => MathF.Round(v, 4);
    private static float Round5(float v) => MathF.Round(v, 5);
}
