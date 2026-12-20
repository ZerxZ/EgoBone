using System.Buffers;
using System.Buffers.Binary;
using System.Text.Json;
using EgoBone.Core.Models;

namespace EgoBone.Core.Container;

public sealed record EskinReadResult(
    EgoSkinPackage Package,
    byte[] AtlasBytes,
    bool ChecksumValid);

public sealed record EanimReadResult(
    EgoAnimationPackage Package,
    bool ChecksumValid);

/// <summary>
/// Zero-allocation Little-Endian binary containers for incremental hot-mountable .eskin (ESKN)
/// outfit packs and portable cross-character .eanim (EANI) animation packs, protected by trailing CRC32.
/// </summary>
public static class ExtensionContainers
{
    private static ReadOnlySpan<byte> SkinMagic => "ESKN"u8;
    private static ReadOnlySpan<byte> AnimMagic => "EANI"u8;
    private const ushort FormatVersion = 1;

    public static void WriteSkin(Stream destination, EgoSkinPackage package, ReadOnlySpan<byte> atlasBytes)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(package);

        byte[] jsonBytes = JsonSerializer.SerializeToUtf8Bytes(package, EgoCompactJsonContext.Default.EgoSkinPackage);
        ushort flags = string.Equals(package.AtlasFormat, "png", StringComparison.OrdinalIgnoreCase)
            ? (ushort)(EboneContainerFlags.AtlasPng | EboneContainerFlags.HasChecksums)
            : (ushort)(EboneContainerFlags.AtlasWebP | EboneContainerFlags.HasChecksums);

        int payloadLen = 16 + jsonBytes.Length + atlasBytes.Length;
        byte[] rented = ArrayPool<byte>.Shared.Rent(payloadLen + 4);
        try
        {
            Span<byte> buf = rented.AsSpan(0, payloadLen + 4);
            SkinMagic.CopyTo(buf[..4]);
            BinaryPrimitives.WriteUInt16LittleEndian(buf[4..6], FormatVersion);
            BinaryPrimitives.WriteUInt16LittleEndian(buf[6..8], flags);
            BinaryPrimitives.WriteUInt32LittleEndian(buf[8..12], checked((uint)jsonBytes.Length));
            BinaryPrimitives.WriteUInt32LittleEndian(buf[12..16], checked((uint)atlasBytes.Length));
            jsonBytes.CopyTo(buf.Slice(16, jsonBytes.Length));
            atlasBytes.CopyTo(buf.Slice(16 + jsonBytes.Length, atlasBytes.Length));

            uint crc = EboneContainer.ComputeCrc32(buf[..payloadLen]);
            BinaryPrimitives.WriteUInt32LittleEndian(buf.Slice(payloadLen, 4), crc);
            destination.Write(buf);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    public static void WriteSkinToFile(string path, EgoSkinPackage package, ReadOnlySpan<byte> atlasBytes)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        using FileStream fs = new(path, FileMode.Create, FileAccess.Write, FileShare.None);
        WriteSkin(fs, package, atlasBytes);
    }

    public static EskinReadResult ReadSkin(Stream source)
    {
        ArgumentNullException.ThrowIfNull(source);
        Span<byte> header = stackalloc byte[16];
        source.ReadExactly(header);
        if (!header[..4].SequenceEqual(SkinMagic))
        {
            throw new InvalidDataException("Invalid .eskin container magic; expected 'ESKN'.");
        }

        ushort version = BinaryPrimitives.ReadUInt16LittleEndian(header[4..6]);
        if (version == 0 || version > FormatVersion)
        {
            throw new NotSupportedException($"Unsupported .eskin version {version}.");
        }

        uint rawJsonLen = BinaryPrimitives.ReadUInt32LittleEndian(header[8..12]);
        uint rawAtlasLen = BinaryPrimitives.ReadUInt32LittleEndian(header[12..16]);
        const uint maxJsonBytes = 64u * 1024u * 1024u;
        const uint maxAtlasBytes = 256u * 1024u * 1024u;
        if (rawJsonLen > maxJsonBytes || rawAtlasLen > maxAtlasBytes)
        {
            throw new InvalidDataException($"Corrupted .eskin payload length (json={rawJsonLen}, atlas={rawAtlasLen}).");
        }

        long remainingRequired = (long)rawJsonLen + rawAtlasLen + 4L;
        if (source.CanSeek && remainingRequired > source.Length - source.Position)
        {
            throw new InvalidDataException($"Truncated .eskin stream: expected {remainingRequired} remaining bytes.");
        }

        int jsonLen = checked((int)rawJsonLen);
        int atlasLen = checked((int)rawAtlasLen);
        int payloadLen = checked(16 + jsonLen + atlasLen);

        byte[] rented = ArrayPool<byte>.Shared.Rent(payloadLen + 4);
        try
        {
            Span<byte> full = rented.AsSpan(0, payloadLen + 4);
            header.CopyTo(full[..16]);
            source.ReadExactly(full[16..]);

            uint expectedCrc = BinaryPrimitives.ReadUInt32LittleEndian(full.Slice(payloadLen, 4));
            uint actualCrc = EboneContainer.ComputeCrc32(full[..payloadLen]);
            bool checksumValid = expectedCrc == actualCrc;

            EgoSkinPackage? pkg = null;
            try
            {
                pkg = JsonSerializer.Deserialize(full.Slice(16, jsonLen), EgoCompactJsonContext.Default.EgoSkinPackage);
            }
            catch (JsonException) when (!checksumValid)
            {
                // Corrupted JSON payload caught cleanly by CRC32 mismatch
            }

            if (pkg is null)
            {
                if (!checksumValid)
                {
                    return new EskinReadResult(
                        new EgoSkinPackage { Skin = new EgoSkin { Id = "corrupted", Name = "Corrupted" } },
                        [],
                        ChecksumValid: false);
                }

                throw new InvalidDataException("Embedded .eskin JSON deserialized to null.");
            }

            byte[] atlas = atlasLen > 0 ? full.Slice(16 + jsonLen, atlasLen).ToArray() : [];
            return new EskinReadResult(pkg, atlas, checksumValid);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    public static EskinReadResult ReadSkinFromFile(string path)
    {
        using FileStream fs = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return ReadSkin(fs);
    }

    public static void WriteAnimation(Stream destination, EgoAnimationPackage package)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(package);

        byte[] jsonBytes = JsonSerializer.SerializeToUtf8Bytes(package, EgoCompactJsonContext.Default.EgoAnimationPackage);
        int payloadLen = 16 + jsonBytes.Length;
        byte[] rented = ArrayPool<byte>.Shared.Rent(payloadLen + 4);
        try
        {
            Span<byte> buf = rented.AsSpan(0, payloadLen + 4);
            AnimMagic.CopyTo(buf[..4]);
            BinaryPrimitives.WriteUInt16LittleEndian(buf[4..6], FormatVersion);
            BinaryPrimitives.WriteUInt16LittleEndian(buf[6..8], (ushort)EboneContainerFlags.HasChecksums);
            BinaryPrimitives.WriteUInt32LittleEndian(buf[8..12], checked((uint)jsonBytes.Length));
            BinaryPrimitives.WriteUInt32LittleEndian(buf[12..16], 0u);
            jsonBytes.CopyTo(buf.Slice(16, jsonBytes.Length));

            uint crc = EboneContainer.ComputeCrc32(buf[..payloadLen]);
            BinaryPrimitives.WriteUInt32LittleEndian(buf.Slice(payloadLen, 4), crc);
            destination.Write(buf);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    public static void WriteAnimationToFile(string path, EgoAnimationPackage package)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        using FileStream fs = new(path, FileMode.Create, FileAccess.Write, FileShare.None);
        WriteAnimation(fs, package);
    }

    public static EanimReadResult ReadAnimation(Stream source)
    {
        ArgumentNullException.ThrowIfNull(source);
        Span<byte> header = stackalloc byte[16];
        source.ReadExactly(header);
        if (!header[..4].SequenceEqual(AnimMagic))
        {
            throw new InvalidDataException("Invalid .eanim container magic; expected 'EANI'.");
        }

        ushort version = BinaryPrimitives.ReadUInt16LittleEndian(header[4..6]);
        if (version == 0 || version > FormatVersion)
        {
            throw new NotSupportedException($"Unsupported .eanim version {version}.");
        }

        uint rawJsonLen = BinaryPrimitives.ReadUInt32LittleEndian(header[8..12]);
        const uint maxJsonBytes = 64u * 1024u * 1024u;
        if (rawJsonLen > maxJsonBytes)
        {
            throw new InvalidDataException($"Corrupted .eanim payload length (json={rawJsonLen}).");
        }

        long remainingRequired = (long)rawJsonLen + 4L;
        if (source.CanSeek && remainingRequired > source.Length - source.Position)
        {
            throw new InvalidDataException($"Truncated .eanim stream: expected {remainingRequired} remaining bytes.");
        }

        int jsonLen = checked((int)rawJsonLen);
        int payloadLen = checked(16 + jsonLen);
        byte[] rented = ArrayPool<byte>.Shared.Rent(payloadLen + 4);
        try
        {
            Span<byte> full = rented.AsSpan(0, payloadLen + 4);
            header.CopyTo(full[..16]);
            source.ReadExactly(full[16..]);

            uint expectedCrc = BinaryPrimitives.ReadUInt32LittleEndian(full.Slice(payloadLen, 4));
            uint actualCrc = EboneContainer.ComputeCrc32(full[..payloadLen]);
            bool checksumValid = expectedCrc == actualCrc;

            EgoAnimationPackage? pkg = null;
            try
            {
                pkg = JsonSerializer.Deserialize(full.Slice(16, jsonLen), EgoCompactJsonContext.Default.EgoAnimationPackage);
            }
            catch (JsonException) when (!checksumValid)
            {
                // Corrupted JSON payload caught cleanly by CRC32 mismatch
            }

            if (pkg is null)
            {
                if (!checksumValid)
                {
                    return new EanimReadResult(new EgoAnimationPackage(), ChecksumValid: false);
                }

                throw new InvalidDataException("Embedded .eanim JSON deserialized to null.");
            }

            return new EanimReadResult(pkg, checksumValid);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    public static EanimReadResult ReadAnimationFromFile(string path)
    {
        using FileStream fs = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return ReadAnimation(fs);
    }
}
