using System.Buffers.Binary;
using System.Text;
using EgoBone.Core.Intake;
using EgoBone.Core.Math;
using EgoBone.Core.Models;
using EgoBone.Core.Workspace;
using SkiaSharp;

namespace EgoBone.Exporters.Live2D;

/// <summary>
/// Input layer specification for Big-Endian layered PSD generation.
/// </summary>
public sealed class PsdExportLayer
{
    public required string Name { get; init; }
    public string FolderGroup { get; init; } = "Body";
    public int Top { get; init; }
    public int Left { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public byte Opacity { get; init; } = 255;
    public required byte[] RgbaPixels { get; init; }
}

/// <summary>
/// Pure-C# Big-Endian Adobe .psd writer supporting PackBits RLE channel compression,
/// Unicode layer names (luni), and Live2D Cubism nested folder groups (lsct section dividers).
/// </summary>
public static class Live2DPsdWriter
{
    private sealed class PsdRecord
    {
        public required string Name { get; init; }
        public int Top { get; init; }
        public int Left { get; init; }
        public int Bottom { get; init; }
        public int Right { get; init; }
        public byte Opacity { get; init; } = 255;
        public int SectionDividerType { get; init; } // 0 = normal layer, 1 = open folder, 3 = </Layer group>
        public Dictionary<short, byte[]> EncodedChannels { get; } = [];
    }

    public static void WriteToFile(
        string outputPsdPath,
        CanvasSize canvas,
        IReadOnlyList<PsdExportLayer> layers,
        bool groupByFolder = true)
    {
        string? dir = Path.GetDirectoryName(outputPsdPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        using FileStream fs = new(outputPsdPath, FileMode.Create, FileAccess.Write, FileShare.None);
        Write(fs, canvas, layers, groupByFolder);
    }

    public static void Write(
        Stream destination,
        CanvasSize canvas,
        IReadOnlyList<PsdExportLayer> layers,
        bool groupByFolder = true)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(layers);

        List<PsdRecord> records = BuildOrderedPsdRecords(layers, groupByFolder);

        // 1. File Header Section (26 bytes, Big-Endian)
        Span<byte> header = stackalloc byte[26];
        "8BPS"u8.CopyTo(header[..4]);
        BinaryPrimitives.WriteUInt16BigEndian(header[4..6], 1); // Version 1 (PSD)
        header[6..12].Clear();                                  // Reserved 6 zero bytes
        BinaryPrimitives.WriteUInt16BigEndian(header[12..14], 4); // 4 channels (RGBA)
        BinaryPrimitives.WriteInt32BigEndian(header[14..18], canvas.Height);
        BinaryPrimitives.WriteInt32BigEndian(header[18..22], canvas.Width);
        BinaryPrimitives.WriteUInt16BigEndian(header[22..24], 8); // 8 bits per channel
        BinaryPrimitives.WriteUInt16BigEndian(header[24..26], 3); // RGB color mode
        destination.Write(header);

        // 2. Color Mode Data Section (length 0)
        WriteUInt32BE(destination, 0);

        // 3. Image Resources Section (length 0)
        WriteUInt32BE(destination, 0);

        // 4. Layer and Mask Information Section
        byte[] layerInfoBytes = SerializeLayerInfo(records);
        using MemoryStream layerMaskSection = new();
        WriteUInt32BE(layerMaskSection, checked((uint)layerInfoBytes.Length));
        layerMaskSection.Write(layerInfoBytes);
        WriteUInt32BE(layerMaskSection, 0); // Global layer mask info length = 0

        byte[] layerMaskBytes = layerMaskSection.ToArray();
        WriteUInt32BE(destination, checked((uint)layerMaskBytes.Length));
        destination.Write(layerMaskBytes);

        // 5. Merged Image Data Section (flattened RGBA composite, PackBits RLE)
        WriteMergedImageData(destination, canvas, layers);
    }

    /// <summary>
    /// Exports a rigged EgoBone task workspace (verified_layers/ or raw_layers/ + document.json)
    /// into a Live2D Cubism-ready Big-Endian layered .psd organized into lsct folder groups.
    /// </summary>
    public static int ExportTaskToPsd(string taskDirectory, string outputPsdPath)
    {
        EgoDocument doc = RigPipelineService.LoadDocument(taskDirectory);
        string verifiedDir = Path.Combine(taskDirectory, "verified_layers");
        string rawDir = Path.Combine(taskDirectory, "raw_layers");
        string sourceDir = Directory.Exists(verifiedDir) && Directory.GetFiles(verifiedDir, "*.png").Length > 0
            ? verifiedDir
            : rawDir;

        Dictionary<string, string> fileBySlot = new(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(sourceDir))
        {
            foreach (string file in Directory.GetFiles(sourceDir, "*.png"))
            {
                string stem = Path.GetFileNameWithoutExtension(file);
                int idx = stem.IndexOf('_');
                string key = idx > 0 && stem[..idx].All(char.IsDigit) ? stem[(idx + 1)..] : stem;
                fileBySlot[key] = file;
            }
        }

        List<PsdExportLayer> exportLayers = [];
        foreach (EgoSlot slot in doc.Slots.OrderBy(static s => s.ZOrder))
        {
            if (!fileBySlot.TryGetValue(slot.Id, out string? pngPath))
            {
                continue;
            }

            using SKBitmap bmp = SourceIntakeAnalyzer.DecodeAsRgba8888(pngPath);
            PixelBbox bounds = SourceIntakeAnalyzer.ComputeSilhouetteMetrics(bmp, out _, out _);
            if (bounds.IsEmpty)
            {
                continue;
            }

            byte[] croppedRgba = ExtractCroppedRgba(bmp, bounds);
            exportLayers.Add(new PsdExportLayer
            {
                Name = slot.Name,
                FolderGroup = string.IsNullOrWhiteSpace(slot.FolderGroup) ? "Body" : slot.FolderGroup,
                Top = bounds.Y,
                Left = bounds.X,
                Width = bounds.Width,
                Height = bounds.Height,
                Opacity = 255,
                RgbaPixels = croppedRgba
            });
        }

        // Export Pass-6 outfit swap layers into dedicated Live2D Cubism Outfit_<skinId> folders
        string outfitsRoot = Path.Combine(taskDirectory, "outfits");
        if (Directory.Exists(outfitsRoot))
        {
            foreach (string outfitDir in Directory.GetDirectories(outfitsRoot).OrderBy(static d => d, StringComparer.OrdinalIgnoreCase))
            {
                string skinId = Path.GetFileName(outfitDir);
                foreach (string png in Directory.GetFiles(outfitDir, "*.png").OrderBy(static f => f, StringComparer.OrdinalIgnoreCase))
                {
                    string stem = Path.GetFileNameWithoutExtension(png);
                    int idx = stem.IndexOf('_');
                    string partName = idx > 0 && stem[..idx].All(char.IsDigit) ? stem[(idx + 1)..] : stem;
                    using SKBitmap bmp = SourceIntakeAnalyzer.DecodeAsRgba8888(png);
                    PixelBbox bounds = SourceIntakeAnalyzer.ComputeSilhouetteMetrics(bmp, out _, out _);
                    if (bounds.IsEmpty) continue;

                    exportLayers.Add(new PsdExportLayer
                    {
                        Name = $"{partName}_{skinId}",
                        FolderGroup = $"Outfit_{skinId}",
                        Top = bounds.Y,
                        Left = bounds.X,
                        Width = bounds.Width,
                        Height = bounds.Height,
                        Opacity = 255,
                        RgbaPixels = ExtractCroppedRgba(bmp, bounds)
                    });
                }
            }
        }

        WriteToFile(outputPsdPath, doc.Canvas, exportLayers, groupByFolder: true);
        return exportLayers.Count;
    }

    private static List<PsdRecord> BuildOrderedPsdRecords(IReadOnlyList<PsdExportLayer> layers, bool groupByFolder)
    {
        List<PsdRecord> records = [];

        if (!groupByFolder)
        {
            foreach (PsdExportLayer layer in layers)
            {
                records.Add(CreateImageRecord(layer));
            }

            return records;
        }

        // Group CONSECUTIVE runs of layers sharing FolderGroup so strict bottom-to-top Z-order
        // is 100% preserved (a foreground arm or front bangs will NEVER be pulled behind lower layers).
        List<(string FolderName, List<PsdExportLayer> Layers)> runs = [];
        Dictionary<string, int> seenCounts = new(StringComparer.Ordinal);
        foreach (PsdExportLayer layer in layers)
        {
            string baseFolder = string.IsNullOrWhiteSpace(layer.FolderGroup) ? "Body" : layer.FolderGroup;
            if (runs.Count > 0 && string.Equals(runs[^1].FolderName, baseFolder, StringComparison.Ordinal))
            {
                runs[^1].Layers.Add(layer);
            }
            else
            {
                int count = seenCounts.GetValueOrDefault(baseFolder, 0);
                seenCounts[baseFolder] = count + 1;
                string runName = count == 0 ? baseFolder : $"{baseFolder}_Front{(count > 1 ? count.ToString() : string.Empty)}";
                runs.Add((runName, [layer]));
            }
        }

        // In PSD bottom-to-top storage order:
        //   1. Bounding section divider (lsct type=3, "</Layer group>")
        //   2. Child image layers (bottom -> top)
        //   3. Folder header (lsct type=1, open folder with folder name)
        foreach ((string folder, List<PsdExportLayer> children) in runs)
        {
            records.Add(CreateFolderMarkerRecord("</Layer group>", sectionDividerType: 3));
            foreach (PsdExportLayer child in children)
            {
                records.Add(CreateImageRecord(child));
            }

            records.Add(CreateFolderMarkerRecord(folder, sectionDividerType: 1));
        }

        return records;
    }

    private static PsdRecord CreateFolderMarkerRecord(string name, int sectionDividerType)
    {
        PsdRecord rec = new()
        {
            Name = name,
            Top = 0,
            Left = 0,
            Bottom = 0,
            Right = 0,
            Opacity = 255,
            SectionDividerType = sectionDividerType
        };

        // Empty 0x0 layer still writes 4 minimal channel headers (2 bytes compression=0 each)
        byte[] emptyChannel = [0, 0];
        rec.EncodedChannels[-1] = emptyChannel;
        rec.EncodedChannels[0] = emptyChannel;
        rec.EncodedChannels[1] = emptyChannel;
        rec.EncodedChannels[2] = emptyChannel;
        return rec;
    }

    private static PsdRecord CreateImageRecord(PsdExportLayer layer)
    {
        PsdRecord rec = new()
        {
            Name = layer.Name,
            Top = layer.Top,
            Left = layer.Left,
            Bottom = layer.Top + layer.Height,
            Right = layer.Left + layer.Width,
            Opacity = layer.Opacity,
            SectionDividerType = 0
        };

        int pixelCount = layer.Width * layer.Height;
        byte[] planeR = new byte[pixelCount];
        byte[] planeG = new byte[pixelCount];
        byte[] planeB = new byte[pixelCount];
        byte[] planeA = new byte[pixelCount];

        ReadOnlySpan<byte> rgba = layer.RgbaPixels;
        for (int i = 0; i < pixelCount; i++)
        {
            int si = i * 4;
            planeR[i] = rgba[si];
            planeG[i] = rgba[si + 1];
            planeB[i] = rgba[si + 2];
            planeA[i] = rgba[si + 3];
        }

        rec.EncodedChannels[-1] = EncodeChannelPackBits(planeA, layer.Width, layer.Height);
        rec.EncodedChannels[0] = EncodeChannelPackBits(planeR, layer.Width, layer.Height);
        rec.EncodedChannels[1] = EncodeChannelPackBits(planeG, layer.Width, layer.Height);
        rec.EncodedChannels[2] = EncodeChannelPackBits(planeB, layer.Width, layer.Height);
        return rec;
    }

    private static byte[] SerializeLayerInfo(List<PsdRecord> records)
    {
        using MemoryStream ms = new();
        // Negative layer count indicates first alpha channel contains merged transparency data
        WriteInt16BE(ms, checked((short)-records.Count));

        short[] channelOrder = [-1, 0, 1, 2];

        foreach (PsdRecord rec in records)
        {
            WriteInt32BE(ms, rec.Top);
            WriteInt32BE(ms, rec.Left);
            WriteInt32BE(ms, rec.Bottom);
            WriteInt32BE(ms, rec.Right);

            WriteUInt16BE(ms, (ushort)channelOrder.Length);
            foreach (short chId in channelOrder)
            {
                WriteInt16BE(ms, chId);
                WriteUInt32BE(ms, checked((uint)rec.EncodedChannels[chId].Length));
            }

            ms.Write("8BIM"u8);
            ms.Write("norm"u8); // Normal blend mode
            ms.WriteByte(rec.Opacity);
            ms.WriteByte(0); // Clipping = base
            ms.WriteByte(rec.SectionDividerType != 0 ? (byte)0x18 : (byte)0x00); // Flags
            ms.WriteByte(0); // Filler

            byte[] extraBytes = BuildExtraLayerData(rec);
            WriteUInt32BE(ms, checked((uint)extraBytes.Length));
            ms.Write(extraBytes);
        }

        // Write channel pixel payloads sequentially
        foreach (PsdRecord rec in records)
        {
            foreach (short chId in channelOrder)
            {
                ms.Write(rec.EncodedChannels[chId]);
            }
        }

        // Pad Layer Info Section length to even boundary
        if ((ms.Length % 2) != 0)
        {
            ms.WriteByte(0);
        }

        return ms.ToArray();
    }

    private static byte[] BuildExtraLayerData(PsdRecord rec)
    {
        using MemoryStream extra = new();
        WriteUInt32BE(extra, 0); // Layer mask data length
        WriteUInt32BE(extra, 0); // Blending ranges length

        // Pascal string padded to 4-byte multiple
        byte[] asciiName = Encoding.Latin1.GetBytes(rec.Name.Length > 255 ? rec.Name[..255] : rec.Name);
        extra.WriteByte((byte)asciiName.Length);
        extra.Write(asciiName);
        int pascalTotal = 1 + asciiName.Length;
        int pad = (4 - (pascalTotal % 4)) % 4;
        for (int i = 0; i < pad; i++)
        {
            extra.WriteByte(0);
        }

        // Tagged block: "luni" Unicode layer name (UTF-16BE)
        byte[] utf16 = Encoding.BigEndianUnicode.GetBytes(rec.Name);
        extra.Write("8BIM"u8);
        extra.Write("luni"u8);
        uint luniLen = checked((uint)(4 + utf16.Length));
        WriteUInt32BE(extra, luniLen);
        WriteInt32BE(extra, rec.Name.Length);
        extra.Write(utf16);
        if ((luniLen % 2) != 0)
        {
            extra.WriteByte(0);
        }

        // Tagged block: "lsct" Section divider setting for Live2D folder hierarchies
        if (rec.SectionDividerType != 0)
        {
            extra.Write("8BIM"u8);
            extra.Write("lsct"u8);
            WriteUInt32BE(extra, 12);
            WriteInt32BE(extra, rec.SectionDividerType);
            extra.Write("8BIM"u8);
            extra.Write("pass"u8); // Pass-through group blend mode
        }

        return extra.ToArray();
    }

    /// <summary>
    /// Encodes a single 8-bit channel plane using Adobe PackBits RLE (compression = 1).
    /// </summary>
    public static byte[] EncodeChannelPackBits(ReadOnlySpan<byte> plane, int width, int height)
    {
        using MemoryStream ms = new();
        WriteUInt16BE(ms, 1); // Compression = 1 (PackBits RLE)

        List<byte[]> encodedRows = new(height);
        for (int y = 0; y < height; y++)
        {
            ReadOnlySpan<byte> row = plane.Slice(y * width, width);
            encodedRows.Add(EncodePackBitsRow(row));
        }

        // Row byte-count table (Big-Endian UInt16 per scanline)
        for (int y = 0; y < height; y++)
        {
            WriteUInt16BE(ms, checked((ushort)encodedRows[y].Length));
        }

        // Row payloads
        for (int y = 0; y < height; y++)
        {
            ms.Write(encodedRows[y]);
        }

        return ms.ToArray();
    }

    public static byte[] EncodePackBitsRow(ReadOnlySpan<byte> row)
    {
        List<byte> output = new(row.Length + 16);
        int i = 0;
        while (i < row.Length)
        {
            // Check for run of >= 3 identical bytes
            int runLen = 1;
            while (i + runLen < row.Length && runLen < 128 && row[i + runLen] == row[i])
            {
                runLen++;
            }

            if (runLen >= 3)
            {
                output.Add(unchecked((byte)(sbyte)(-(runLen - 1))));
                output.Add(row[i]);
                i += runLen;
            }
            else
            {
                int litStart = i;
                int litLen = 0;
                while (i < row.Length && litLen < 128)
                {
                    if (i + 2 < row.Length && row[i] == row[i + 1] && row[i] == row[i + 2])
                    {
                        break;
                    }

                    i++;
                    litLen++;
                }

                output.Add((byte)(litLen - 1));
                for (int k = 0; k < litLen; k++)
                {
                    output.Add(row[litStart + k]);
                }
            }
        }

        return [.. output];
    }

    private static void WriteMergedImageData(Stream destination, CanvasSize canvas, IReadOnlyList<PsdExportLayer> layers)
    {
        int w = canvas.Width;
        int h = canvas.Height;
        int total = w * h;
        byte[] compR = new byte[total];
        byte[] compG = new byte[total];
        byte[] compB = new byte[total];
        byte[] compA = new byte[total];

        foreach (PsdExportLayer layer in layers)
        {
            ReadOnlySpan<byte> src = layer.RgbaPixels;
            for (int y = 0; y < layer.Height; y++)
            {
                int dy = layer.Top + y;
                if ((uint)dy >= (uint)h) continue;
                for (int x = 0; x < layer.Width; x++)
                {
                    int dx = layer.Left + x;
                    if ((uint)dx >= (uint)w) continue;

                    int si = ((y * layer.Width) + x) * 4;
                    float sa = (src[si + 3] / 255f) * (layer.Opacity / 255f);
                    if (sa <= 0f) continue;

                    int di = (dy * w) + dx;
                    float da = compA[di] / 255f;
                    float outA = sa + (da * (1f - sa));
                    if (outA > 1e-5f)
                    {
                        compR[di] = (byte)System.Math.Clamp((int)MathF.Round(((src[si] * sa) + (compR[di] * da * (1f - sa))) / outA), 0, 255);
                        compG[di] = (byte)System.Math.Clamp((int)MathF.Round(((src[si + 1] * sa) + (compG[di] * da * (1f - sa))) / outA), 0, 255);
                        compB[di] = (byte)System.Math.Clamp((int)MathF.Round(((src[si + 2] * sa) + (compB[di] * da * (1f - sa))) / outA), 0, 255);
                        compA[di] = (byte)System.Math.Clamp((int)MathF.Round(outA * 255f), 0, 255);
                    }
                }
            }
        }

        // Compression = 1 (PackBits RLE across all 4 planar channels R, G, B, A)
        WriteUInt16BE(destination, 1);

        byte[][] planes = [compR, compG, compB, compA];
        List<byte[]> allRows = new(4 * h);
        for (int c = 0; c < 4; c++)
        {
            ReadOnlySpan<byte> plane = planes[c];
            for (int y = 0; y < h; y++)
            {
                allRows.Add(EncodePackBitsRow(plane.Slice(y * w, w)));
            }
        }

        foreach (byte[] row in allRows)
        {
            WriteUInt16BE(destination, checked((ushort)row.Length));
        }

        foreach (byte[] row in allRows)
        {
            destination.Write(row);
        }
    }

    private static byte[] ExtractCroppedRgba(SKBitmap source, PixelBbox bounds)
    {
        int srcW = source.Width;
        ReadOnlySpan<byte> src = SourceIntakeAnalyzer.GetPixelSpan(source);
        byte[] dst = new byte[bounds.Width * bounds.Height * 4];
        for (int y = 0; y < bounds.Height; y++)
        {
            int srcRow = ((bounds.Y + y) * srcW + bounds.X) * 4;
            int dstRow = y * bounds.Width * 4;
            src.Slice(srcRow, bounds.Width * 4).CopyTo(dst.AsSpan(dstRow, bounds.Width * 4));
        }

        return dst;
    }

    private static void WriteInt16BE(Stream s, short value)
    {
        Span<byte> buf = stackalloc byte[2];
        BinaryPrimitives.WriteInt16BigEndian(buf, value);
        s.Write(buf);
    }

    private static void WriteUInt16BE(Stream s, ushort value)
    {
        Span<byte> buf = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(buf, value);
        s.Write(buf);
    }

    private static void WriteInt32BE(Stream s, int value)
    {
        Span<byte> buf = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(buf, value);
        s.Write(buf);
    }

    private static void WriteUInt32BE(Stream s, uint value)
    {
        Span<byte> buf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(buf, value);
        s.Write(buf);
    }
}
