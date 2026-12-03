using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace ExcalidrawZ.Canvas.Hosting;

/// <summary>
/// Serves the bundled Excalidraw application from loopback, matching the Apple
/// client's local-host model without requiring an HTTP URL reservation.
/// </summary>
public sealed class LocalCanvasServer : IDisposable, IAsyncDisposable
{
    private readonly string contentRoot;
    private readonly int requestedPort;
    private readonly CancellationTokenSource cancellationSource = new();
    private TcpListener? listener;
    private Task? acceptLoop;

    public LocalCanvasServer(string contentRoot, int port)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(contentRoot);
        ArgumentOutOfRangeException.ThrowIfNegative(port);

        this.contentRoot = Path.GetFullPath(contentRoot);
        requestedPort = port;
    }

    public Uri? BaseUri { get; private set; }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(cancellationSource.IsCancellationRequested, this);
        if (listener is not null)
        {
            return;
        }

        if (!Directory.Exists(contentRoot))
        {
            throw new DirectoryNotFoundException(
                $"The canvas content directory does not exist: {contentRoot}");
        }

        TcpListener candidate = new(IPAddress.Loopback, requestedPort);
        try { candidate.Start(); }
        catch (SocketException exception) when (requestedPort != 0 && exception.SocketErrorCode == SocketError.AddressAlreadyInUse)
        {
            // A previous build or another window may still own the preferred port.
            // Serve this build's own assets on an available loopback port.
            candidate.Stop();
            candidate = new TcpListener(IPAddress.Loopback, 0);
            candidate.Start();
        }
        listener = candidate;
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        BaseUri = new Uri($"http://127.0.0.1:{port.ToString(CultureInfo.InvariantCulture)}/");
        acceptLoop = AcceptLoopAsync(listener, cancellationSource.Token);
    }

    public void Dispose()
    {
        cancellationSource.Cancel();
        listener?.Stop();
        listener = null;
        cancellationSource.Dispose();
        GC.SuppressFinalize(this);
    }

    public async ValueTask DisposeAsync()
    {
        cancellationSource.Cancel();
        listener?.Stop();
        listener = null;

        if (acceptLoop is not null)
        {
            try
            {
                await acceptLoop.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        cancellationSource.Dispose();
        GC.SuppressFinalize(this);
    }

    private async Task AcceptLoopAsync(TcpListener activeListener, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                TcpClient client = await activeListener.AcceptTcpClientAsync(cancellationToken)
                    .ConfigureAwait(false);
                _ = HandleClientAsync(client, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (SocketException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken cancellationToken)
    {
        using (client)
        await using (NetworkStream stream = client.GetStream())
        using (StreamReader reader = new(
            stream,
            Encoding.ASCII,
            detectEncodingFromByteOrderMarks: false,
            bufferSize: 4096,
            leaveOpen: true))
        {
            string? requestLine = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(requestLine))
            {
                return;
            }

            string[] requestParts = requestLine.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
            if (requestParts.Length != 3 ||
                (requestParts[0] != "GET" && requestParts[0] != "HEAD"))
            {
                await WriteErrorAsync(stream, 405, "Method Not Allowed", cancellationToken)
                    .ConfigureAwait(false);
                return;
            }

            for (int headerCount = 0; headerCount < 100; headerCount++)
            {
                string? header = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (string.IsNullOrEmpty(header))
                {
                    break;
                }
            }

            string? filePath = ResolveFilePath(requestParts[1]);
            if (filePath is null || !File.Exists(filePath))
            {
                await WriteErrorAsync(stream, 404, "Not Found", cancellationToken)
                    .ConfigureAwait(false);
                return;
            }

            FileInfo file = new(filePath);
            string responseHeaders =
                "HTTP/1.1 200 OK\r\n" +
                $"Content-Length: {file.Length.ToString(CultureInfo.InvariantCulture)}\r\n" +
                $"Content-Type: {GetContentType(file.Extension)}\r\n" +
                "Cache-Control: no-cache\r\n" +
                "X-Content-Type-Options: nosniff\r\n" +
                "Connection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(responseHeaders), cancellationToken)
                .ConfigureAwait(false);

            if (requestParts[0] == "GET")
            {
                await using FileStream fileStream = file.OpenRead();
                await fileStream.CopyToAsync(stream, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private string? ResolveFilePath(string requestTarget)
    {
        string path = requestTarget.Split('?', 2)[0];
        try
        {
            path = Uri.UnescapeDataString(path);
        }
        catch (UriFormatException)
        {
            return null;
        }

        path = path.TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
        if (string.IsNullOrEmpty(path))
        {
            path = "index.html";
        }

        string fullPath = Path.GetFullPath(Path.Combine(contentRoot, path));
        string relativePath = Path.GetRelativePath(contentRoot, fullPath);
        if (relativePath == ".." ||
            relativePath.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
        {
            return null;
        }

        return fullPath;
    }

    private static async Task WriteErrorAsync(
        NetworkStream stream,
        int statusCode,
        string reason,
        CancellationToken cancellationToken)
    {
        byte[] body = Encoding.UTF8.GetBytes(reason);
        string headers =
            $"HTTP/1.1 {statusCode.ToString(CultureInfo.InvariantCulture)} {reason}\r\n" +
            $"Content-Length: {body.Length.ToString(CultureInfo.InvariantCulture)}\r\n" +
            "Content-Type: text/plain; charset=utf-8\r\n" +
            "Connection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(headers), cancellationToken)
            .ConfigureAwait(false);
        await stream.WriteAsync(body, cancellationToken).ConfigureAwait(false);
    }

    private static string GetContentType(string extension) => extension.ToLowerInvariant() switch
    {
        ".css" => "text/css; charset=utf-8",
        ".html" => "text/html; charset=utf-8",
        ".js" or ".mjs" => "text/javascript; charset=utf-8",
        ".json" or ".map" => "application/json; charset=utf-8",
        ".png" => "image/png",
        ".svg" => "image/svg+xml",
        ".wasm" => "application/wasm",
        ".woff" => "font/woff",
        ".woff2" => "font/woff2",
        ".ttf" => "font/ttf",
        _ => "application/octet-stream",
    };
}
