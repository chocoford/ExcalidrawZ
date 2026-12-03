using System.Security.Cryptography;

namespace ExcalidrawZ.Domain.Collaboration;

public sealed record CollaborationRoomLink(string RoomId, string? SuggestedName)
{
    private const byte CustomSchemeKey = 0xAA;

    public string InvitationUrl =>
        $"https://excalidraw.com/#room={RoomId}";

    public string AppInvitationUrl => "excalidraw://collab/" +
        Convert.ToHexStringLower(System.Text.Encoding.UTF8.GetBytes(RoomId).Select(value => (byte)(value ^ CustomSchemeKey)).ToArray()) +
        (SuggestedName is null ? "" : "?name=" + Uri.EscapeDataString(SuggestedName));

    public static CollaborationRoomLink Create(string? name = null)
    {
        string room = $"{RandomToken(15)},{RandomToken(16)}";
        return new CollaborationRoomLink(room, NormalizeName(name));
    }

    public static bool TryParse(string value, out CollaborationRoomLink? result)
    {
        result = null;
        string input = value.Trim();
        if (string.IsNullOrEmpty(input))
        {
            return false;
        }

        string? roomId = null;
        string? name = null;
        if (Uri.TryCreate(input, UriKind.Absolute, out Uri? uri))
        {
            if (uri.Scheme == Uri.UriSchemeHttps &&
                string.Equals(uri.Host, "excalidraw.com", StringComparison.OrdinalIgnoreCase))
            {
                const string prefix = "#room=";
                roomId = uri.Fragment.StartsWith(prefix, StringComparison.Ordinal)
                    ? Uri.UnescapeDataString(uri.Fragment[prefix.Length..])
                    : null;
                name = GetQueryValue(uri.Query, "name");
            }
            else if ((string.Equals(uri.Scheme, "excalidrawz", StringComparison.OrdinalIgnoreCase) ||
                      string.Equals(uri.Scheme, "excalidraw", StringComparison.OrdinalIgnoreCase)) &&
                     string.Equals(uri.Host, "collab", StringComparison.OrdinalIgnoreCase))
            {
                roomId = DecodeCustomRoomId(uri.AbsolutePath.Trim('/'));
                name = GetQueryValue(uri.Query, "name");
            }
        }
        else
        {
            roomId = input;
        }

        roomId = roomId?.Trim();
        if (!IsValidRoomId(roomId))
        {
            return false;
        }

        result = new CollaborationRoomLink(roomId!, NormalizeName(name));
        return true;
    }

    public static bool IsValidRoomId(string? roomId)
    {
        if (roomId is null)
        {
            return false;
        }
        string[] parts = roomId.Split(',', StringSplitOptions.TrimEntries);
        return parts.Length == 2 && parts[0].Length == 20 && parts[1].Length == 22;
    }

    private static string RandomToken(int byteCount)
    {
        return Convert.ToBase64String(RandomNumberGenerator.GetBytes(byteCount))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    private static string? DecodeCustomRoomId(string encoded)
    {
        if (encoded.Length == 0 || encoded.Length % 2 != 0)
        {
            return null;
        }

        byte[] decoded = new byte[encoded.Length / 2];
        for (int index = 0; index < decoded.Length; index++)
        {
            if (!byte.TryParse(
                encoded.AsSpan(index * 2, 2),
                System.Globalization.NumberStyles.HexNumber,
                provider: null,
                out byte value))
            {
                return null;
            }
            decoded[index] = (byte)(value ^ CustomSchemeKey);
        }
        return System.Text.Encoding.UTF8.GetString(decoded);
    }

    private static string? GetQueryValue(string query, string key)
    {
        foreach (string component in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] pair = component.Split('=', 2);
            if (string.Equals(Uri.UnescapeDataString(pair[0]), key, StringComparison.Ordinal))
            {
                return pair.Length == 2 ? Uri.UnescapeDataString(pair[1].Replace('+', ' ')) : string.Empty;
            }
        }
        return null;
    }

    private static string? NormalizeName(string? name) =>
        string.IsNullOrWhiteSpace(name) ? null : name.Trim();
}
