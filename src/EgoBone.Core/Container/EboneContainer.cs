using System.Buffers;
using System.Buffers.Binary;
using System.Text.Json;
using EgoBone.Core.Models;

namespace EgoBone.Core.Container;

[Flags]
public enum EboneContainerFlags : ushort
{
    None = 0,
    AtlasWebP = 1 << 0,
    AtlasPng = 1 << 1,
    HasChecksums = 1 << 2
}

/// <summary>
/// Fixed 16-byte Little-Endian header for .ebone (EGOB) binary packages.
/// </summary>
public readonly record struct EboneHeader(
    ushort Version,
    EboneContainerFlags Flags,
    uint JsonChunkLength,
    uint AtlasChunkLength)
{
    public const int ByteSize = 16;
    public const ushort CurrentVersion = 1;
    public const int ChecksumTrailerBytes = 8;

    public bool HasChecksums => (Flags & EboneContainerFlags.HasChecksums) != 0;
    public string AtlasExtension => (Flags & EboneContainerFlags.AtlasPng) != 0 ? "png" : "webp";
}

/// <summary>
/// Decoded .ebone archive containing the parsed EgoDocument and raw atlas bytes.
/// </summary>
public sealed record EbonePackage(
    EboneHeader Header,
    EgoDocument Document,
    byte[] AtlasBytes,
    bool ChecksumValid);

/// <summary>
/// Zero-allocation Little-Endian reader and writer for the .ebone (EGOB) container format.
/// </summary>
public static class EboneContainer
{
    private static ReadOnlySpan<byte> Magic => "EGOB"u8;

    private static readonly uint[] Crc32Table = BuildCrc32Table();

    public static void Write(
        Stream destination,
        EgoDocument document,
        ReadOnlySpan<byte> atlasBytes,
        bool includeChecksums = true)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(document);

        byte[] jsonBytes = JsonSerializer.SerializeToUtf8Bytes(document, EgoCompactJsonContext.Default.EgoDocument);

        EboneContainerFlags flags = string.Equals(document.AtlasFormat, "png", StringComparison.OrdinalIgnoreCase)
            ? EboneContainerFlags.AtlasPng
            : EboneContainerFlags.AtlasWebP;

        if (includeChecksums)
        {
            flags |= EboneContainerFlags.HasChecksums;
        }

        Span<byte> header = stackalloc byte[EboneHeader.ByteSize];
        Magic.CopyTo(header[..4]);
        BinaryPrimitives.WriteUInt16LittleEndian(header[4..6], EboneHeader.CurrentVersion);
        BinaryPrimitives.WriteUInt16LittleEndian(header[6..8], (ushort)flags);
        BinaryPrimitives.WriteUInt32LittleEndian(header[8..12], checked((uint)jsonBytes.Length));
        BinaryPrimitives.WriteUInt32LittleEndian(header[12..16], checked((uint)atlasBytes.Length));

        destination.Write(header);
        destination.Write(jsonBytes);
        destination.Write(atlasBytes);

        if (includeChecksums)
        {
            Span<byte> trailer = stackalloc byte[EboneHeader.ChecksumTrailerBytes];
            BinaryPrimitives.WriteUInt32LittleEndian(trailer[..4], ComputeCrc32(jsonBytes));
            BinaryPrimitives.WriteUInt32LittleEndian(trailer[4..8], ComputeCrc32(atlasBytes));
            destination.Write(trailer);
        }
    }

    public static void WriteToFile(
        string filePath,
        EgoDocument document,
        ReadOnlySpan<byte> atlasBytes,
        bool includeChecksums = true)
    {
        string? directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        using FileStream fs = new(filePath, FileMode.Create, FileAccess.Write, FileShare.None);
        Write(fs, document, atlasBytes, includeChecksums);
    }

    public static EboneHeader ReadHeader(Stream source)
    {
        ArgumentNullException.ThrowIfNull(source);

        Span<byte> header = stackalloc byte[EboneHeader.ByteSize];
        source.ReadExactly(header);

        if (!header[..4].SequenceEqual(Magic))
        {
            throw new InvalidDataException("Invalid .ebone container magic header; expected 'EGOB'.");
        }

        ushort version = BinaryPrimitives.ReadUInt16LittleEndian(header[4..6]);
        if (version == 0 || version > EboneHeader.CurrentVersion)
        {
            throw new NotSupportedException($"Unsupported .ebone container version {version}.");
        }

        EboneContainerFlags flags = (EboneContainerFlags)BinaryPrimitives.ReadUInt16LittleEndian(header[6..8]);
        uint jsonLength = BinaryPrimitives.ReadUInt32LittleEndian(header[8..12]);
        uint atlasLength = BinaryPrimitives.ReadUInt32LittleEndian(header[12..16]);

        return new EboneHeader(version, flags, jsonLength, atlasLength);
    }

    public static EbonePackage Read(Stream source)
    {
        EboneHeader header = ReadHeader(source);

        int jsonLen = checked((int)header.JsonChunkLength);
        int atlasLen = checked((int)header.AtlasChunkLength);

        byte[] rentedJson = ArrayPool<byte>.Shared.Rent(jsonLen);
        try
        {
            Span<byte> jsonSpan = rentedJson.AsSpan(0, jsonLen);
            source.ReadExactly(jsonSpan);

            EgoDocument document = JsonSerializer.Deserialize(jsonSpan, EgoCompactJsonContext.Default.EgoDocument)
                ?? throw new InvalidDataException("Embedded .ebone JSON payload deserialized to null.");

            byte[] atlasBytes = new byte[atlasLen];
            if (atlasLen > 0)
            {
                source.ReadExactly(atlasBytes);
            }

            bool checksumValid = true;
            if (header.HasChecksums)
            {
                Span<byte> trailer = stackalloc byte[EboneHeader.ChecksumTrailerBytes];
                source.ReadExactly(trailer);
                uint expectedJsonCrc = BinaryPrimitives.ReadUInt32LittleEndian(trailer[..4]);
                uint expectedAtlasCrc = BinaryPrimitives.ReadUInt32LittleEndian(trailer[4..8]);
                uint actualJsonCrc = ComputeCrc32(jsonSpan);
                uint actualAtlasCrc = ComputeCrc32(atlasBytes);
                checksumValid = expectedJsonCrc == actualJsonCrc && expectedAtlasCrc == actualAtlasCrc;
            }

            return new EbonePackage(header, document, atlasBytes, checksumValid);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rentedJson);
        }
    }

    public static EbonePackage ReadFromFile(string filePath)
    {
        using FileStream fs = new(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Read(fs);
    }

    public static uint ComputeCrc32(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFFu;
        uint[] table = Crc32Table;
        for (int i = 0; i < data.Length; i++)
        {
            crc = table[(crc ^ data[i]) & 0xFF] ^ (crc >> 8);
        }

        return ~crc;
    }

    private static uint[] BuildCrc32Table()
    {
        uint[] table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int bit = 0; bit < 8; bit++)
            {
                c = (c & 1u) != 0 ? (0xEDB88320u ^ (c >> 1)) : (c >> 1);
            }

            table[i] = c;
        }

        return table;
    }
}
