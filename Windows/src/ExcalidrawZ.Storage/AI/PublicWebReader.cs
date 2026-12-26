using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace ExcalidrawZ.Storage.AI;

/// <summary>Credential-free public HTTPS fetches. DNS results are checked and pinned for the connection.</summary>
public static class PublicWebReader
{
    public static bool IsPublicAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address) || address.IsIPv6LinkLocal || address.IsIPv6Multicast || address.IsIPv6SiteLocal) return false;
        byte[] bytes = address.GetAddressBytes();
        if (bytes.Length == 16) return (bytes[0] & 0xe0) == 0x20 && !(bytes[0] == 0x20 && bytes[1] == 0x02) && !(bytes[0] == 0x20 && bytes[1] == 0x01 && bytes[2] == 0 && bytes[3] == 0);
        return bytes[0] is not (0 or 10 or 127) && bytes[0] < 224 && !(bytes[0] == 169 && bytes[1] == 254) &&
            !(bytes[0] == 172 && bytes[1] is >= 16 and <= 31) && !(bytes[0] == 192 && bytes[1] == 168) && !(bytes[0] == 100 && bytes[1] is >= 64 and <= 127);
    }
    public static async Task<string> ReadAsync(Uri uri, CancellationToken token = default)
    {
        using SocketsHttpHandler handler = new() { AllowAutoRedirect = false, UseCookies = false, UseProxy = false };
        handler.ConnectCallback = async (context, cancellation) =>
        {
            IPAddress[] addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, cancellation).ConfigureAwait(false);
            if (addresses.Length == 0 || addresses.Any(address => !IsPublicAddress(address))) throw new IOException("Choose a public website.");
            foreach (var address in addresses)
            {
                Socket socket = new(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                try { await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), cancellation).ConfigureAwait(false); return new NetworkStream(socket, ownsSocket: true); }
                catch (SocketException) { socket.Dispose(); }
                catch { socket.Dispose(); throw; }
            }
            throw new IOException("The website could not be reached.");
        };
        using HttpClient client = new(handler) { Timeout = TimeSpan.FromSeconds(25) };
        for (int redirect = 0; redirect < 4; redirect++)
        {
            if (uri.Scheme != "https" || uri.UserInfo.Length > 0 || !uri.IsDefaultPort || uri.AbsoluteUri.Length > 4096) throw new ArgumentException("Use a public HTTPS website address.");
            using HttpRequestMessage request = new(HttpMethod.Get, uri);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } location)
            { uri = location.IsAbsoluteUri ? location : new Uri(uri, location); continue; }
            response.EnsureSuccessStatusCode();
            string mime = response.Content.Headers.ContentType?.MediaType ?? "";
            if (!mime.StartsWith("text/", StringComparison.OrdinalIgnoreCase) && mime is not ("application/json" or "application/xml")) throw new IOException("This website did not return readable text.");
            if (response.Content.Headers.ContentLength > 1024 * 1024) throw new IOException("The web page is too large.");
            using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false); using MemoryStream bytes = new(); byte[] buffer = new byte[16384];
            while (await stream.ReadAsync(buffer, token).ConfigureAwait(false) is > 0 and var read)
            { if (bytes.Length + read > 1024 * 1024) throw new IOException("The web page is too large."); bytes.Write(buffer, 0, read); }
            string text = Encoding.UTF8.GetString(bytes.ToArray());
            if (mime.Contains("html", StringComparison.OrdinalIgnoreCase))
            {
                text = Regex.Replace(text, @"<(script|style)\b[^>]*>[\s\S]*?</\1>", " ", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
                text = WebUtility.HtmlDecode(Regex.Replace(text, "<[^>]+>", " ", RegexOptions.None, TimeSpan.FromSeconds(1)));
            }
            return text[..Math.Min(text.Length, 32000)];
        }
        throw new IOException("The website redirected too many times.");
    }
}
