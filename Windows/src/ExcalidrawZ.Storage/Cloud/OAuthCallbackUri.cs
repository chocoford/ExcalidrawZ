using System.Security.Cryptography;
using System.Text;

namespace ExcalidrawZ.Storage.Cloud;

public static class OAuthCallbackUri
{
    public const int MaximumLength = 16 * 1024;

    public static bool IsLoopback(Uri uri) => uri.IsAbsoluteUri && uri.Scheme == "http" &&
        uri.Host is ("localhost" or "127.0.0.1") && uri.Port is >= 1024 and <= 65535;

    public static bool IsNative(Uri uri) => uri.IsAbsoluteUri &&
        (uri.Scheme.StartsWith("db-", StringComparison.Ordinal) || uri.Scheme.StartsWith("msal", StringComparison.Ordinal) || uri.Scheme == "excalidrawz-auth") &&
        uri.UserInfo.Length == 0 && uri.Host.Length > 0 && uri.IsDefaultPort;

    public static void ValidateRedirect(Uri uri)
    {
        if ((!IsLoopback(uri) && !IsNative(uri)) || uri.Query.Length > 0 || uri.Fragment.Length > 0 || uri.UserInfo.Length > 0)
            throw new ArgumentException("Use a registered native application callback or a localhost desktop callback.");
    }

    public static Dictionary<string, string> ReadQuery(Uri uri)
    {
        if (uri.AbsoluteUri.Length > MaximumLength) throw new ArgumentException("The authorization response is too large.");
        Dictionary<string, string> values = new(StringComparer.Ordinal);
        foreach (string field in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] pair = field.Split('=', 2);
            string key = Uri.UnescapeDataString(pair[0].Replace('+', ' '));
            string value = pair.Length == 2 ? Uri.UnescapeDataString(pair[1].Replace('+', ' ')) : "";
            if (!values.TryAdd(key, value)) throw new ArgumentException("The authorization response has duplicate parameters.");
        }
        return values;
    }

    public static bool Matches(Uri received, Uri expected, string state)
    {
        if (!received.IsAbsoluteUri || received.AbsoluteUri.Length > MaximumLength || received.Fragment.Length > 0 || received.UserInfo.Length > 0 ||
            received.Scheme != expected.Scheme || received.Host != expected.Host || received.Port != expected.Port ||
            !received.AbsolutePath.Equals(expected.AbsolutePath, StringComparison.Ordinal)) return false;
        try
        {
            var fields = ReadQuery(received);
            if (!fields.TryGetValue("state", out string? actual) || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(state), Encoding.UTF8.GetBytes(actual))) return false;
            return fields.TryGetValue("code", out string? code) && code.Length > 0 && !fields.ContainsKey("error") ||
                fields.TryGetValue("error", out string? error) && error.Length > 0 && !fields.ContainsKey("code");
        }
        catch (ArgumentException) { return false; }
    }
}
