using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using EgoBone.Core.Models;

namespace EgoBone.Core.Intake;

/// <summary>
/// Pure-C# Big-Endian PNG binary chunk scanner extracting tEXt / iTXt / zTXt prompt metadata
/// from NovelAI Diffusion V5 (NAI5), Automatic1111/Forge, and ComfyUI PNG outputs without decoding pixels.
/// </summary>
public static class PngMetadataSniffer
{
    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private static readonly char[] TagSeparators = [',', ';', '\n', '\r', '|'];

    public static PngPromptMetadata SniffFile(string filePath)
    {
        using FileStream fs = new(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Sniff(fs);
    }

    public static PngPromptMetadata Sniff(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        PngPromptMetadata result = new();
        Span<byte> sig = stackalloc byte[8];
        if (!TryReadExact(stream, sig) || !sig.SequenceEqual(PngSignature))
        {
            return result;
        }

        Span<byte> chunkHeader = stackalloc byte[8];
        Span<byte> crcBuf = stackalloc byte[4];

        while (TryReadExact(stream, chunkHeader))
        {
            uint length = BinaryPrimitives.ReadUInt32BigEndian(chunkHeader[..4]);
            ReadOnlySpan<byte> type = chunkHeader[4..8];

            if (type.SequenceEqual("IEND"u8))
            {
                break;
            }

            bool isText = type.SequenceEqual("tEXt"u8);
            bool isZtxt = type.SequenceEqual("zTXt"u8);
            bool isItxt = type.SequenceEqual("iTXt"u8);

            if ((isText || isZtxt || isItxt) && length <= 4 * 1024 * 1024)
            {
                int len = (int)length;
                byte[] rented = ArrayPool<byte>.Shared.Rent(len);
                try
                {
                    Span<byte> data = rented.AsSpan(0, len);
                    if (!TryReadExact(stream, data))
                    {
                        break;
                    }

                    if (isText)
                    {
                        ParseTextChunk(data, result.RawChunks);
                    }
                    else if (isZtxt)
                    {
                        ParseZtxtChunk(data, result.RawChunks);
                    }
                    else if (isItxt)
                    {
                        ParseItxtChunk(data, result.RawChunks);
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(rented);
                }
            }
            else
            {
                if (stream.CanSeek)
                {
                    stream.Seek(length, SeekOrigin.Current);
                }
                else
                {
                    SkipBytes(stream, length);
                }
            }

            if (!TryReadExact(stream, crcBuf))
            {
                break;
            }
        }

        InterpretExtractedChunks(result);
        return result;
    }

    private static void ParseTextChunk(ReadOnlySpan<byte> data, Dictionary<string, string> chunks)
    {
        int nullIdx = data.IndexOf((byte)0);
        if (nullIdx <= 0)
        {
            return;
        }

        string keyword = Encoding.Latin1.GetString(data[..nullIdx]);
        string text = Encoding.Latin1.GetString(data[(nullIdx + 1)..]);
        chunks[keyword] = text;
    }

    private static void ParseZtxtChunk(ReadOnlySpan<byte> data, Dictionary<string, string> chunks)
    {
        int nullIdx = data.IndexOf((byte)0);
        if (nullIdx <= 0 || nullIdx + 2 >= data.Length)
        {
            return;
        }

        string keyword = Encoding.Latin1.GetString(data[..nullIdx]);
        byte compressionMethod = data[nullIdx + 1];
        if (compressionMethod != 0)
        {
            return;
        }

        ReadOnlySpan<byte> compressed = data[(nullIdx + 2)..];
        if (TryDecompressZlib(compressed, out string? decompressed) && decompressed is not null)
        {
            chunks[keyword] = decompressed;
        }
    }

    private static void ParseItxtChunk(ReadOnlySpan<byte> data, Dictionary<string, string> chunks)
    {
        int nullIdx = data.IndexOf((byte)0);
        if (nullIdx <= 0 || nullIdx + 3 >= data.Length)
        {
            return;
        }

        string keyword = Encoding.Latin1.GetString(data[..nullIdx]);
        byte compressionFlag = data[nullIdx + 1];
        byte compressionMethod = data[nullIdx + 2];

        ReadOnlySpan<byte> rest = data[(nullIdx + 3)..];
        int langNull = rest.IndexOf((byte)0);
        if (langNull < 0)
        {
            return;
        }

        rest = rest[(langNull + 1)..];
        int translatedNull = rest.IndexOf((byte)0);
        if (translatedNull < 0)
        {
            return;
        }

        ReadOnlySpan<byte> payload = rest[(translatedNull + 1)..];
        if (compressionFlag == 0)
        {
            chunks[keyword] = Encoding.UTF8.GetString(payload);
        }
        else if (compressionFlag == 1 && compressionMethod == 0)
        {
            if (TryDecompressZlib(payload, out string? decompressed) && decompressed is not null)
            {
                chunks[keyword] = decompressed;
            }
        }
    }

    private static bool TryDecompressZlib(ReadOnlySpan<byte> compressed, out string? text)
    {
        try
        {
            using MemoryStream input = new(compressed.ToArray(), writable: false);
            using ZLibStream zlib = new(input, CompressionMode.Decompress);
            using StreamReader reader = new(zlib, Encoding.UTF8);
            text = reader.ReadToEnd();
            return true;
        }
        catch
        {
            text = null;
            return false;
        }
    }

    private static void InterpretExtractedChunks(PngPromptMetadata metadata)
    {
        // 1. NovelAI Diffusion V5 / V4 (Software == NovelAI or Comment JSON + Description)
        bool isNovelAi = metadata.RawChunks.TryGetValue("Software", out string? software) &&
                         software.Contains("NovelAI", StringComparison.OrdinalIgnoreCase);

        if (isNovelAi || metadata.RawChunks.ContainsKey("Comment"))
        {
            if (metadata.RawChunks.TryGetValue("Description", out string? desc) && !string.IsNullOrWhiteSpace(desc))
            {
                metadata.SourceGenerator = "NovelAI";
                metadata.RawPrompt = desc.Trim();
            }

            if (metadata.RawChunks.TryGetValue("Comment", out string? commentJson) &&
                commentJson.TrimStart().StartsWith('{'))
            {
                try
                {
                    using JsonDocument doc = JsonDocument.Parse(commentJson);
                    JsonElement root = doc.RootElement;
                    if (root.TryGetProperty("prompt", out JsonElement promptEl) && promptEl.ValueKind == JsonValueKind.String)
                    {
                        metadata.SourceGenerator = "NovelAI";
                        metadata.RawPrompt = promptEl.GetString() ?? metadata.RawPrompt;
                    }

                    if (root.TryGetProperty("uc", out JsonElement ucEl) && ucEl.ValueKind == JsonValueKind.String)
                    {
                        metadata.NegativePrompt = ucEl.GetString() ?? string.Empty;
                    }
                }
                catch (JsonException)
                {
                    // Ignore malformed user comment JSON
                }
            }
        }

        // 2. Automatic1111 / Forge ("parameters")
        if (string.IsNullOrWhiteSpace(metadata.RawPrompt) &&
            metadata.RawChunks.TryGetValue("parameters", out string? a1111Params))
        {
            metadata.SourceGenerator = "A1111";
            int negIdx = a1111Params.IndexOf("Negative prompt:", StringComparison.OrdinalIgnoreCase);
            int stepsIdx = a1111Params.IndexOf("Steps:", StringComparison.OrdinalIgnoreCase);

            if (negIdx >= 0)
            {
                metadata.RawPrompt = a1111Params[..negIdx].Trim();
                int negStart = negIdx + "Negative prompt:".Length;
                int negEnd = stepsIdx > negStart ? stepsIdx : a1111Params.Length;
                metadata.NegativePrompt = a1111Params[negStart..negEnd].Trim();
            }
            else
            {
                metadata.RawPrompt = (stepsIdx > 0 ? a1111Params[..stepsIdx] : a1111Params).Trim();
            }
        }

        // 3. ComfyUI ("prompt" JSON graph)
        if (string.IsNullOrWhiteSpace(metadata.RawPrompt) &&
            metadata.RawChunks.TryGetValue("prompt", out string? comfyPrompt) &&
            comfyPrompt.TrimStart().StartsWith('{'))
        {
            metadata.SourceGenerator = "ComfyUI";
            List<string> collectedTexts = [];
            try
            {
                using JsonDocument doc = JsonDocument.Parse(comfyPrompt);
                foreach (JsonProperty nodeProp in doc.RootElement.EnumerateObject())
                {
                    if (nodeProp.Value.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    if (nodeProp.Value.TryGetProperty("inputs", out JsonElement inputs) &&
                        inputs.ValueKind == JsonValueKind.Object &&
                        inputs.TryGetProperty("text", out JsonElement textEl) &&
                        textEl.ValueKind == JsonValueKind.String)
                    {
                        string? textVal = textEl.GetString();
                        if (!string.IsNullOrWhiteSpace(textVal) &&
                            !textVal.Contains("bad anatomy", StringComparison.OrdinalIgnoreCase) &&
                            !textVal.Contains("lowres", StringComparison.OrdinalIgnoreCase))
                        {
                            collectedTexts.Add(textVal.Trim());
                        }
                    }
                }
            }
            catch (JsonException)
            {
                // Ignore non-JSON Comfy prompt
            }

            if (collectedTexts.Count > 0)
            {
                metadata.RawPrompt = string.Join(", ", collectedTexts);
            }
        }

        // Normalize tags for downstream optional-layer pruning & framing corroboration
        if (!string.IsNullOrWhiteSpace(metadata.RawPrompt))
        {
            HashSet<string> dedup = new(StringComparer.OrdinalIgnoreCase);
            foreach (string rawPart in metadata.RawPrompt.Split(TagSeparators, StringSplitOptions.RemoveEmptyEntries))
            {
                string cleaned = NormalizePromptTag(rawPart);
                if (cleaned.Length > 0 && dedup.Add(cleaned))
                {
                    metadata.NormalizedTags.Add(cleaned);
                }
            }
        }
    }

    private static string NormalizePromptTag(string raw)
    {
        // Strip NAI/A1111 weighting syntax: {}, [], (), :1.2
        StringBuilder sb = new(raw.Length);
        foreach (char ch in raw)
        {
            if (ch is '{' or '}' or '[' or ']' or '(' or ')')
            {
                continue;
            }

            sb.Append(ch == '_' ? ' ' : char.ToLowerInvariant(ch));
        }

        string s = sb.ToString().Trim();
        int colonIdx = s.LastIndexOf(':');
        if (colonIdx > 0 && float.TryParse(s[(colonIdx + 1)..], out _))
        {
            s = s[..colonIdx].Trim();
        }

        return s;
    }

    private static bool TryReadExact(Stream stream, Span<byte> buffer)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int read = stream.Read(buffer[total..]);
            if (read == 0)
            {
                return false;
            }

            total += read;
        }

        return true;
    }

    private static void SkipBytes(Stream stream, uint length)
    {
        byte[] skip = ArrayPool<byte>.Shared.Rent(4096);
        try
        {
            long remaining = length;
            while (remaining > 0)
            {
                int toRead = (int)System.Math.Min(remaining, skip.Length);
                int read = stream.Read(skip, 0, toRead);
                if (read == 0)
                {
                    break;
                }

                remaining -= read;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(skip);
        }
    }
}
