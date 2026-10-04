using System.Web;
using System.Net;

namespace ExcalidrawZ.Domain.Libraries;

public static class LibraryCatalogLink
{
    public static Uri GetDirectDownloadUri(Uri libraryUri)
    {
        ArgumentNullException.ThrowIfNull(libraryUri);
        if (!IsSupportedDownloadUri(libraryUri)) throw new ArgumentException("The library download URL is not supported.", nameof(libraryUri));
        if (!libraryUri.IsDefaultPort || !libraryUri.Host.Equals("libraries.excalidraw.com", StringComparison.OrdinalIgnoreCase) ||
            !libraryUri.AbsolutePath.StartsWith("/libraries/", StringComparison.Ordinal) ||
            !libraryUri.AbsolutePath.EndsWith(".excalidrawlib", StringComparison.OrdinalIgnoreCase)) return libraryUri;

        string[] segments = Uri.UnescapeDataString(libraryUri.AbsolutePath).Split('/');
        if (segments.Skip(1).Any(segment => segment is "" or "." or ".." || segment.Contains('\\', StringComparison.Ordinal)))
            throw new ArgumentException("The catalog library path is invalid.", nameof(libraryUri));
        // The catalog is deployed from this public repository; static assets need no browser verification here.
        string path = string.Join('/', segments.Skip(1).Select(Uri.EscapeDataString));
        return new Uri("https://raw.githubusercontent.com/excalidraw/excalidraw-libraries/main/" + path);
    }

    public static Uri? GetLibraryUri(string navigation)
    {
        if (!Uri.TryCreate(navigation, UriKind.Absolute, out Uri? uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !(uri.Host.Equals("excalidraw.com", StringComparison.OrdinalIgnoreCase) ||
              uri.Host.EndsWith(".excalidraw.com", StringComparison.OrdinalIgnoreCase)) ||
            uri.Host.Equals("libraries.excalidraw.com", StringComparison.OrdinalIgnoreCase)) return null;
        string? value = HttpUtility.ParseQueryString(uri.Query)["addLibrary"] ??
            HttpUtility.ParseQueryString(uri.Fragment.TrimStart('#'))["addLibrary"];
        return Uri.TryCreate(value, UriKind.Absolute, out Uri? library) &&
            IsSupportedDownloadUri(library)
            ? library : null;
    }

    public static bool IsSupportedDownloadUri(Uri uri)
    {
        if (!uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps || uri.IsLoopback || !string.IsNullOrEmpty(uri.UserInfo)) return false;
        if (!IPAddress.TryParse(uri.Host.Trim('[', ']'), out var address)) return true;
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        byte[] bytes = address.GetAddressBytes();
        if (bytes.Length == 4) return bytes[0] is not (0 or 10 or 127) && bytes[0] < 224 &&
            !(bytes[0] == 169 && bytes[1] == 254) && !(bytes[0] == 172 && bytes[1] is >= 16 and <= 31) &&
            !(bytes[0] == 192 && bytes[1] == 168);
        return !address.IsIPv6LinkLocal && !address.IsIPv6Multicast && (bytes[0] & 0xfe) != 0xfc && !address.Equals(IPAddress.IPv6Any);
    }
}
