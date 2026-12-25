using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using ExcalidrawZ.Domain.Documents;

namespace ExcalidrawZ.Storage.Documents;

/// <summary>Reads the editable scene stored by Excalidraw's PNG/SVG exporters.</summary>
public static class DrawingSceneImporter
{
    public const int MaximumBytes = 64 * 1024 * 1024;
    private const string Mime = "application/vnd.excalidraw+json";
    private static ReadOnlySpan<byte> PngSignature => [137, 80, 78, 71, 13, 10, 26, 10];
    private static readonly uint[] CrcTable = CreateCrcTable();

    public static ExcalidrawDocument Read(ReadOnlySpan<byte> content, string extension)
    {
        if (content.IsEmpty || content.Length > MaximumBytes)
            throw new InvalidDataException("Choose a drawing no larger than 64 MB.");
        return extension.ToLowerInvariant() switch
        {
            ".png" => ReadPng(content)!,
            ".svg" => ReadSvg(Encoding.UTF8.GetString(content))!,
            _ => ExcalidrawDocument.Parse(Encoding.UTF8.GetString(content).TrimStart('\uFEFF')),
        };
    }

    public static ExcalidrawDocument? ReadEmbeddedImage(ReadOnlySpan<byte> content, string extension)
    {
        if (content.IsEmpty || content.Length > MaximumBytes) throw new InvalidDataException("Choose an image no larger than 64 MB.");
        return extension.ToLowerInvariant() switch
        {
            ".png" => ReadPng(content, allowMissing: true),
            ".svg" => ReadSvg(Encoding.UTF8.GetString(content), allowMissing: true),
            _ => null,
        };
    }

    public static bool IsSceneImage(string path) =>
        Path.GetExtension(path).Equals(".png", StringComparison.OrdinalIgnoreCase) ||
        Path.GetExtension(path).Equals(".svg", StringComparison.OrdinalIgnoreCase);

    public static string DisplayName(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        return IsSceneImage(path) && name.EndsWith(".excalidraw", StringComparison.OrdinalIgnoreCase)
            ? Path.GetFileNameWithoutExtension(name) : name;
    }

    private static ExcalidrawDocument? ReadPng(ReadOnlySpan<byte> bytes, bool allowMissing = false)
    {
        if (!bytes.StartsWith(PngSignature)) throw new InvalidDataException("This is not a PNG image.");
        ReadOnlySpan<byte> textType = default, textData = default;
        int offset = 8;
        while (offset < bytes.Length)
        {
            if (bytes.Length - offset < 12) throw new InvalidDataException("The PNG image is incomplete.");
            uint size = BinaryPrimitives.ReadUInt32BigEndian(bytes[offset..]);
            if (size > bytes.Length - offset - 12) throw new InvalidDataException("The PNG chunk is incomplete.");
            ReadOnlySpan<byte> type = bytes.Slice(offset + 4, 4);
            ReadOnlySpan<byte> data = bytes.Slice(offset + 8, (int)size);
            uint expected = BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(offset + 8 + (int)size, 4));
            if (Crc32(bytes.Slice(offset + 4, 4 + (int)size)) != expected)
                throw new InvalidDataException("The PNG chunk checksum is invalid.");
            if (type.SequenceEqual("IEND"u8))
            {
                if (size != 0) throw new InvalidDataException("The PNG end chunk is invalid.");
                if (!textType.IsEmpty) return DecodePngText(textType, textData);
                if (allowMissing) return null;
                throw new InvalidDataException("This image has no editable drawing. Export it with embedded scene data first.");
            }
            if (textType.IsEmpty && (type.SequenceEqual("tEXt"u8) || type.SequenceEqual("zTXt"u8) || type.SequenceEqual("iTXt"u8)))
            {
                int separator = data.IndexOf((byte)0);
                if (separator > 0 && Encoding.Latin1.GetString(data[..separator]) == Mime)
                {
                    textType = type;
                    textData = data[(separator + 1)..];
                }
            }
            offset += checked((int)size + 12);
        }
        throw new InvalidDataException("The PNG image is incomplete.");
    }

    private static ExcalidrawDocument DecodePngText(ReadOnlySpan<byte> type, ReadOnlySpan<byte> payload)
    {
        if (type.SequenceEqual("tEXt"u8)) return DecodePayload(Encoding.Latin1.GetString(payload));
        if (type.SequenceEqual("zTXt"u8))
        {
            if (payload.IsEmpty || payload[0] != 0) throw new InvalidDataException("Invalid PNG compression.");
            return DecodePayload(Encoding.Latin1.GetString(Inflate(payload[1..])));
        }
        if (payload.Length < 4 || payload[0] > 1 || payload[1] != 0)
            throw new InvalidDataException("Invalid international PNG text.");
        bool compressed = payload[0] == 1;
        payload = payload[2..];
        for (int i = 0; i < 2; i++)
        {
            int end = payload.IndexOf((byte)0);
            if (end < 0) throw new InvalidDataException("Invalid international PNG text.");
            payload = payload[(end + 1)..];
        }
        return DecodePayload(Encoding.UTF8.GetString(compressed ? Inflate(payload) : payload.ToArray()));
    }

    private static ExcalidrawDocument? ReadSvg(string svg, bool allowMissing = false)
    {
        if (!svg.Contains("payload-type:" + Mime, StringComparison.Ordinal))
        {
            if (allowMissing) return null;
            throw new InvalidDataException("This SVG has no editable drawing. Export it with embedded scene data first.");
        }
        const string startMarker = "<!-- payload-start -->", endMarker = "<!-- payload-end -->";
        int start = svg.IndexOf(startMarker, StringComparison.Ordinal);
        int end = start < 0 ? -1 : svg.IndexOf(endMarker, start + startMarker.Length, StringComparison.Ordinal);
        if (end < 0) throw new InvalidDataException("The embedded SVG drawing is incomplete.");
        byte[] bytes = Convert.FromBase64String(svg[(start + startMarker.Length)..end].Trim());
        return DecodePayload(Encoding.UTF8.GetString(bytes));
    }

    private static ExcalidrawDocument DecodePayload(string text)
    {
        using JsonDocument payload = JsonDocument.Parse(text);
        JsonElement root = payload.RootElement;
        if (root.TryGetProperty("encoded", out JsonElement encoded))
        {
            if (root.GetProperty("encoding").GetString() != "bstring")
                throw new InvalidDataException("The embedded drawing encoding is unsupported.");
            string value = encoded.GetString() ?? throw new InvalidDataException("The embedded drawing is empty.");
            if (value.Any(character => character > 255)) throw new InvalidDataException("Invalid drawing byte string.");
            byte[] bytes = Encoding.Latin1.GetBytes(value);
            text = Encoding.UTF8.GetString(root.GetProperty("compressed").GetBoolean() ? Inflate(bytes) : bytes);
        }
        ExcalidrawDocument document = ExcalidrawDocument.Parse(text);
        if (!document.Root.TryGetProperty("elements", out _) ||
            !document.Root.TryGetProperty("type", out var type) || type.GetString() is not ("excalidraw" or Mime))
            throw new InvalidDataException("The image does not contain an Excalidraw scene.");
        return document;
    }

    private static byte[] Inflate(ReadOnlySpan<byte> compressed)
    {
        using MemoryStream input = new(compressed.ToArray());
        using ZLibStream inflater = new(input, CompressionMode.Decompress);
        using MemoryStream result = new();
        byte[] buffer = new byte[16 * 1024];
        int read;
        while ((read = inflater.Read(buffer)) > 0)
        {
            if (result.Length + read > MaximumBytes) throw new InvalidDataException("The embedded drawing is too large.");
            result.Write(buffer, 0, read);
        }
        return result.ToArray();
    }

    private static uint Crc32(ReadOnlySpan<byte> bytes)
    {
        uint crc = uint.MaxValue;
        foreach (byte value in bytes)
            crc = (crc >> 8) ^ CrcTable[(byte)(crc ^ value)];
        return ~crc;
    }

    private static uint[] CreateCrcTable()
    {
        uint[] table = new uint[256];
        for (uint index = 0; index < table.Length; index++)
        {
            uint crc = index;
            for (int bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xedb88320u : 0);
            table[index] = crc;
        }
        return table;
    }
}
