using System.Buffers.Binary;
using System.Text;
using EgoBone.Core.Intake;
using EgoBone.Core.Math;
using SkiaSharp;

namespace EgoBone.Core.Pipeline;

/// <summary>
/// Decoded PSD layer record extracted by PsdImporter.
/// </summary>
public sealed class ImportedPsdLayer
{
    public required string Name { get; init; }
    public required string FolderPath { get; init; }
    public int Top { get; init; }
    public int Left { get; init; }
    public int Bottom { get; init; }
    public int Right { get; init; }
    public byte Opacity { get; init; }
    public bool IsFolderMarker { get; init; }
    public int SectionDividerType { get; init; }
    public byte[]? RgbaPixels { get; init; }

    public int Width => System.Math.Max(0, Right - Left);
    public int Height => System.Math.Max(0, Bottom - Top);
}

public sealed class ImportedPsdDocument
{
    public CanvasSize Canvas { get; init; }
    public List<ImportedPsdLayer> Layers { get; init; } = [];
}

/// <summary>
/// Pure-C# Big-Endian Adobe .psd parser supporting uncompressed (0) and PackBits RLE (1) channels,
/// lsct folder hierarchies, and luni Unicode layer names for pre-layered Live2D/character PSD intake.
/// </summary>
public static class PsdImporter
{
    private static ReadOnlySpan<byte> PsdSignature => "8BPS"u8;

    public static ImportedPsdDocument ReadFile(string psdPath)
    {
        using FileStream fs = new(psdPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Read(fs);
    }

    public static ImportedPsdDocument Read(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        Span<byte> header = stackalloc byte[26];
        stream.ReadExactly(header);

        if (!header[..4].SequenceEqual(PsdSignature))
        {
            throw new InvalidDataException("Invalid PSD header signature; expected '8BPS'.");
        }

        ushort version = BinaryPrimitives.ReadUInt16BigEndian(header[4..6]);
        if (version != 1)
        {
            throw new NotSupportedException($"Only standard PSD version 1 is supported (got {version}).");
        }

        int height = BinaryPrimitives.ReadInt32BigEndian(header[14..18]);
        int width = BinaryPrimitives.ReadInt32BigEndian(header[18..22]);
        ushort depth = BinaryPrimitives.ReadUInt16BigEndian(header[22..24]);
        ushort colorMode = BinaryPrimitives.ReadUInt16BigEndian(header[24..26]);

        if (depth != 8 || colorMode != 3)
        {
            throw new NotSupportedException($"Only 8-bit RGB PSD files are supported (got depth={depth}, colorMode={colorMode}).");
        }

        // Skip Color Mode Data + Image Resources sections
        uint colorModeLen = ReadUInt32BE(stream);
        SkipExact(stream, colorModeLen);
        uint imageResourcesLen = ReadUInt32BE(stream);
        SkipExact(stream, imageResourcesLen);

        // Layer and Mask Information Section
        uint layerMaskSectionLen = ReadUInt32BE(stream);
        if (layerMaskSectionLen == 0)
        {
            return new ImportedPsdDocument { Canvas = new CanvasSize(width, height) };
        }

        long sectionEnd = stream.Position + layerMaskSectionLen;
        uint layerInfoLen = ReadUInt32BE(stream);
        if (layerInfoLen == 0)
        {
            stream.Position = sectionEnd;
            return new ImportedPsdDocument { Canvas = new CanvasSize(width, height) };
        }

        short rawLayerCount = ReadInt16BE(stream);
        int layerCount = System.Math.Abs((int)rawLayerCount);

        List<RawLayerHeader> headers = new(layerCount);
        for (int i = 0; i < layerCount; i++)
        {
            headers.Add(ReadLayerRecord(stream));
        }

        // Read channel pixel payloads in order
        List<ImportedPsdLayer> parsed = new(layerCount);
        Stack<string> folderStack = new();

        // PSD stores layers bottom-to-top; traverse and track lsct section dividers
        for (int i = 0; i < headers.Count; i++)
        {
            RawLayerHeader rec = headers[i];
            int lw = System.Math.Max(0, rec.Right - rec.Left);
            int lh = System.Math.Max(0, rec.Bottom - rec.Top);

            Dictionary<short, byte[]> channelPlanes = [];
            foreach ((short channelId, uint dataLen) in rec.Channels)
            {
                if (dataLen < 2)
                {
                    SkipExact(stream, dataLen);
                    continue;
                }

                ushort compression = ReadUInt16BE(stream);
                long remaining = dataLen - 2;

                if (lw == 0 || lh == 0)
                {
                    SkipExact(stream, remaining);
                    continue;
                }

                if (compression == 0)
                {
                    byte[] rawPlane = new byte[lw * lh];
                    int toRead = (int)System.Math.Min(rawPlane.Length, remaining);
                    stream.ReadExactly(rawPlane.AsSpan(0, toRead));
                    if (remaining > toRead)
                    {
                        SkipExact(stream, remaining - toRead);
                    }

                    channelPlanes[channelId] = rawPlane;
                }
                else if (compression == 1)
                {
                    byte[] decodedPlane = DecodePackBitsPlane(stream, lw, lh, remaining);
                    channelPlanes[channelId] = decodedPlane;
                }
                else
                {
                    SkipExact(stream, remaining);
                }
            }

            if (rec.SectionDividerType == 3)
            {
                // Bounding divider marks start of a folder group in bottom-to-top PSD order
                folderStack.Push(rec.Name);
            }
            else if (rec.SectionDividerType is 1 or 2)
            {
                if (folderStack.Count > 0)
                {
                    folderStack.Pop();
                }
            }

            byte[]? rgba = null;
            if (!rec.IsFolderMarker && lw > 0 && lh > 0)
            {
                rgba = InterleaveChannelsToRgba(lw, lh, channelPlanes);
            }

            string folderPath = folderStack.Count > 0
                ? string.Join("/", folderStack.Reverse())
                : "Root";

            parsed.Add(new ImportedPsdLayer
            {
                Name = rec.Name,
                FolderPath = folderPath,
                Top = rec.Top,
                Left = rec.Left,
                Bottom = rec.Bottom,
                Right = rec.Right,
                Opacity = rec.Opacity,
                IsFolderMarker = rec.IsFolderMarker,
                SectionDividerType = rec.SectionDividerType,
                RgbaPixels = rgba
            });
        }

        // Resolve proper folder paths for layers enclosed between divider(3) and folder header(1/2)
        AssignFolderHierarchy(parsed);

        return new ImportedPsdDocument
        {
            Canvas = new CanvasSize(width, height),
            Layers = parsed
        };
    }

    /// <summary>
    /// Extracts all visible image layers from a PSD into a task workspace's raw_layers/ and builds 00_source_clean.png.
    /// </summary>
    public static int ExtractPsdToTaskWorkspace(string psdPath, string taskDirectory)
    {
        ImportedPsdDocument doc = ReadFile(psdPath);
        Directory.CreateDirectory(taskDirectory);
        string rawDir = Path.Combine(taskDirectory, "raw_layers");
        Directory.CreateDirectory(rawDir);

        int w = doc.Canvas.Width;
        int h = doc.Canvas.Height;

        using SKBitmap composite = new(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul));
        using SKCanvas compCanvas = new(composite);
        compCanvas.Clear(SKColors.Transparent);

        int exportedCount = 0;
        for (int i = 0; i < doc.Layers.Count; i++)
        {
            ImportedPsdLayer layer = doc.Layers[i];
            if (layer.IsFolderMarker || layer.RgbaPixels is null || layer.Width <= 0 || layer.Height <= 0)
            {
                continue;
            }

            using SKBitmap fullCanvasLayer = new(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Unpremul));
            Span<byte> dst = SourceIntakeAnalyzer.GetPixelSpan(fullCanvasLayer);
            dst.Clear();

            ReadOnlySpan<byte> src = layer.RgbaPixels;
            for (int y = 0; y < layer.Height; y++)
            {
                int dy = layer.Top + y;
                if ((uint)dy >= (uint)h) continue;
                for (int x = 0; x < layer.Width; x++)
                {
                    int dx = layer.Left + x;
                    if ((uint)dx >= (uint)w) continue;
                    int sIdx = ((y * layer.Width) + x) * 4;
                    int dIdx = ((dy * w) + dx) * 4;
                    dst[dIdx] = src[sIdx];
                    dst[dIdx + 1] = src[sIdx + 1];
                    dst[dIdx + 2] = src[sIdx + 2];
                    dst[dIdx + 3] = (byte)((src[sIdx + 3] * layer.Opacity) / 255);
                }
            }

            string safeName = SanitizeFileName(layer.Name);
            string outFile = Path.Combine(rawDir, $"{exportedCount:D2}_{safeName}.png");
            SourceIntakeAnalyzer.SavePng(fullCanvasLayer, outFile);
            using SKBitmap premulLayer = SourceIntakeAnalyzer.ConvertToRgba8888Premul(fullCanvasLayer);
            compCanvas.DrawBitmap(premulLayer, 0, 0);
            exportedCount++;
        }

        using SKBitmap compositeUnpremul = SourceIntakeAnalyzer.ConvertToRgba8888Unpremul(composite);
        SourceIntakeAnalyzer.SavePng(compositeUnpremul, Path.Combine(taskDirectory, "00_source_clean.png"));
        return exportedCount;
    }

    private static void AssignFolderHierarchy(List<ImportedPsdLayer> layers)
    {
        // Walk top-to-bottom (reverse of PSD storage order): folder header(1/2) opens folder, divider(3) closes folder
        Stack<string> activeFolders = new();
        for (int i = layers.Count - 1; i >= 0; i--)
        {
            ImportedPsdLayer layer = layers[i];
            if (layer.SectionDividerType is 1 or 2)
            {
                activeFolders.Push(layer.Name);
            }
            else if (layer.SectionDividerType == 3)
            {
                if (activeFolders.Count > 0)
                {
                    activeFolders.Pop();
                }
            }
            else if (activeFolders.Count > 0)
            {
                layers[i] = new ImportedPsdLayer
                {
                    Name = layer.Name,
                    FolderPath = string.Join("/", activeFolders.Reverse()),
                    Top = layer.Top,
                    Left = layer.Left,
                    Bottom = layer.Bottom,
                    Right = layer.Right,
                    Opacity = layer.Opacity,
                    IsFolderMarker = layer.IsFolderMarker,
                    SectionDividerType = layer.SectionDividerType,
                    RgbaPixels = layer.RgbaPixels
                };
            }
        }
    }

    private sealed class RawLayerHeader
    {
        public int Top;
        public int Left;
        public int Bottom;
        public int Right;
        public List<(short ChannelId, uint DataLength)> Channels = [];
        public byte Opacity = 255;
        public string Name = string.Empty;
        public int SectionDividerType;
        public bool IsFolderMarker => SectionDividerType is 1 or 2 or 3;
    }

    private static RawLayerHeader ReadLayerRecord(Stream stream)
    {
        RawLayerHeader rec = new()
        {
            Top = ReadInt32BE(stream),
            Left = ReadInt32BE(stream),
            Bottom = ReadInt32BE(stream),
            Right = ReadInt32BE(stream)
        };

        ushort channelCount = ReadUInt16BE(stream);
        for (int c = 0; c < channelCount; c++)
        {
            short channelId = ReadInt16BE(stream);
            uint dataLen = ReadUInt32BE(stream);
            rec.Channels.Add((channelId, dataLen));
        }

        Span<byte> blendSig = stackalloc byte[4];
        stream.ReadExactly(blendSig); // "8BIM"
        Span<byte> blendKey = stackalloc byte[4];
        stream.ReadExactly(blendKey);

        rec.Opacity = ReadByteExact(stream);
        _ = ReadByteExact(stream); // clipping
        _ = ReadByteExact(stream); // flags
        _ = ReadByteExact(stream); // filler

        uint extraLen = ReadUInt32BE(stream);
        long extraEnd = stream.Position + extraLen;

        // Layer mask data
        uint maskLen = ReadUInt32BE(stream);
        SkipExact(stream, maskLen);

        // Layer blending ranges
        uint rangesLen = ReadUInt32BE(stream);
        SkipExact(stream, rangesLen);

        // Pascal string padded to multiple of 4 bytes
        byte nameLen = ReadByteExact(stream);
        byte[] nameBytes = new byte[nameLen];
        if (nameLen > 0)
        {
            stream.ReadExactly(nameBytes);
        }

        rec.Name = Encoding.Latin1.GetString(nameBytes);
        int pascalTotal = 1 + nameLen;
        int pad = (4 - (pascalTotal % 4)) % 4;
        if (pad > 0)
        {
            SkipExact(stream, pad);
        }

        // Additional Layer Information tagged blocks (8BIM + key + len + payload)
        Span<byte> tagHeader = stackalloc byte[12];
        while (stream.Position + 12 <= extraEnd)
        {
            stream.ReadExactly(tagHeader);
            if (!tagHeader[..4].SequenceEqual("8BIM"u8) && !tagHeader[..4].SequenceEqual("8B64"u8))
            {
                break;
            }

            ReadOnlySpan<byte> key = tagHeader[4..8];
            uint blockLen = BinaryPrimitives.ReadUInt32BigEndian(tagHeader[8..12]);
            long nextPos = stream.Position + blockLen + (blockLen % 2);

            if (key.SequenceEqual("lsct"u8) && blockLen >= 4)
            {
                rec.SectionDividerType = ReadInt32BE(stream);
            }
            else if (key.SequenceEqual("luni"u8) && blockLen >= 4)
            {
                int charCount = ReadInt32BE(stream);
                if (charCount > 0 && (charCount * 2) <= blockLen - 4)
                {
                    byte[] utf16 = new byte[charCount * 2];
                    stream.ReadExactly(utf16);
                    rec.Name = Encoding.BigEndianUnicode.GetString(utf16).TrimEnd('\0');
                }
            }

            stream.Position = System.Math.Min(nextPos, extraEnd);
        }

        stream.Position = extraEnd;
        return rec;
    }

    private static byte[] DecodePackBitsPlane(Stream stream, int width, int height, long remainingBytes)
    {
        long startPos = stream.Position;
        ushort[] rowByteCounts = new ushort[height];
        for (int y = 0; y < height; y++)
        {
            rowByteCounts[y] = ReadUInt16BE(stream);
        }

        byte[] plane = new byte[width * height];
        for (int y = 0; y < height; y++)
        {
            int packedLen = rowByteCounts[y];
            byte[] packed = new byte[packedLen];
            stream.ReadExactly(packed);

            int dstOffset = y * width;
            int dstEnd = dstOffset + width;
            int p = 0;
            while (p < packedLen && dstOffset < dstEnd)
            {
                sbyte header = unchecked((sbyte)packed[p++]);
                if (header >= 0)
                {
                    int literalCount = header + 1;
                    int copyCount = System.Math.Min(literalCount, System.Math.Min(packedLen - p, dstEnd - dstOffset));
                    packed.AsSpan(p, copyCount).CopyTo(plane.AsSpan(dstOffset, copyCount));
                    p += literalCount;
                    dstOffset += copyCount;
                }
                else if (header != -128)
                {
                    int repeatCount = (-header) + 1;
                    if (p < packedLen)
                    {
                        byte val = packed[p++];
                        int fillCount = System.Math.Min(repeatCount, dstEnd - dstOffset);
                        plane.AsSpan(dstOffset, fillCount).Fill(val);
                        dstOffset += fillCount;
                    }
                }
            }
        }

        long consumed = stream.Position - startPos;
        if (consumed < remainingBytes)
        {
            SkipExact(stream, remainingBytes - consumed);
        }

        return plane;
    }

    private static byte[] InterleaveChannelsToRgba(int width, int height, Dictionary<short, byte[]> planes)
    {
        int pixelCount = width * height;
        byte[] rgba = new byte[pixelCount * 4];
        planes.TryGetValue(0, out byte[]? r);
        planes.TryGetValue(1, out byte[]? g);
        planes.TryGetValue(2, out byte[]? b);
        planes.TryGetValue(-1, out byte[]? a);

        for (int i = 0; i < pixelCount; i++)
        {
            int di = i * 4;
            rgba[di] = r is not null ? r[i] : (byte)0;
            rgba[di + 1] = g is not null ? g[i] : (byte)0;
            rgba[di + 2] = b is not null ? b[i] : (byte)0;
            rgba[di + 3] = a is not null ? a[i] : (byte)255;
        }

        return rgba;
    }

    private static byte ReadByteExact(Stream s)
    {
        int b = s.ReadByte();
        if (b < 0) throw new EndOfStreamException();
        return (byte)b;
    }

    private static short ReadInt16BE(Stream s)
    {
        Span<byte> buf = stackalloc byte[2];
        s.ReadExactly(buf);
        return BinaryPrimitives.ReadInt16BigEndian(buf);
    }

    private static ushort ReadUInt16BE(Stream s)
    {
        Span<byte> buf = stackalloc byte[2];
        s.ReadExactly(buf);
        return BinaryPrimitives.ReadUInt16BigEndian(buf);
    }

    private static int ReadInt32BE(Stream s)
    {
        Span<byte> buf = stackalloc byte[4];
        s.ReadExactly(buf);
        return BinaryPrimitives.ReadInt32BigEndian(buf);
    }

    private static uint ReadUInt32BE(Stream s)
    {
        Span<byte> buf = stackalloc byte[4];
        s.ReadExactly(buf);
        return BinaryPrimitives.ReadUInt32BigEndian(buf);
    }

    private static void SkipExact(Stream s, long count)
    {
        if (count <= 0) return;
        if (s.CanSeek)
        {
            s.Seek(count, SeekOrigin.Current);
        }
        else
        {
            byte[] buf = new byte[(int)System.Math.Min(4096, count)];
            long rem = count;
            while (rem > 0)
            {
                int n = (int)System.Math.Min(buf.Length, rem);
                s.ReadExactly(buf.AsSpan(0, n));
                rem -= n;
            }
        }
    }

    private static string SanitizeFileName(string name)
    {
        StringBuilder sb = new(name.Length);
        foreach (char c in name)
        {
            sb.Append(char.IsLetterOrDigit(c) || c is '-' or '_' ? char.ToLowerInvariant(c) : '_');
        }

        return sb.Length > 0 ? sb.ToString().Trim('_') : "layer";
    }
}
