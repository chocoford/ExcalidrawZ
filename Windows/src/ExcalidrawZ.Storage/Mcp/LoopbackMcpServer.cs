using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

namespace ExcalidrawZ.Storage.Mcp;

public sealed class LoopbackMcpServer(Func<JsonObject, CancellationToken, Task<JsonNode?>> handle) : IAsyncDisposable
{
    private readonly CancellationTokenSource cancellation = new();
    private readonly HashSet<Task> clients = [];
    private readonly object gate = new();
    private TcpListener? listener;
    private Task? acceptLoop;
    public int Port { get; private set; }

    public void Start(int port = 8490)
    {
        if (listener is not null) return;
        listener = new(IPAddress.Loopback, port); listener.Start(); Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        acceptLoop = AcceptAsync(listener, cancellation.Token);
    }
    private async Task AcceptAsync(TcpListener server, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                TcpClient client = await server.AcceptTcpClientAsync(token).ConfigureAwait(false);
                Task task = ServeAsync(client, token);
                lock (gate) clients.Add(task);
                _ = task.ContinueWith(completed => { lock (gate) clients.Remove(completed); }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (SocketException) when (token.IsCancellationRequested) { }
    }

    private async Task ServeAsync(TcpClient client, CancellationToken serverToken)
    {
        using (client)
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(serverToken))
        {
            timeout.CancelAfter(TimeSpan.FromMinutes(2)); CancellationToken token = timeout.Token;
            using var stream = client.GetStream();
            try
            {
                byte[] header = new byte[16 * 1024]; int count = 0, end = -1;
                while (count < header.Length && end < 0)
                {
                    int read = await stream.ReadAsync(header.AsMemory(count), token).ConfigureAwait(false);
                    if (read == 0) return;
                    count += read; end = header.AsSpan(0, count).IndexOf("\r\n\r\n"u8);
                }
                if (end < 0) { await RespondAsync(stream, 413, null, token).ConfigureAwait(false); return; }
                string[] lines = Encoding.ASCII.GetString(header, 0, end).Split("\r\n", StringSplitOptions.None);
                string[] first = lines[0].Split(' ');
                Dictionary<string, string> headers = new(StringComparer.OrdinalIgnoreCase);
                foreach (string line in lines.Skip(1)) { int separator = line.IndexOf(':'); if (separator > 0) headers[line[..separator]] = line[(separator + 1)..].Trim(); }
                string authority = "127.0.0.1:" + Port.ToString(CultureInfo.InvariantCulture), alternate = "localhost:" + Port.ToString(CultureInfo.InvariantCulture);
                if (!headers.TryGetValue("Host", out string? host) || host != authority && host != alternate ||
                    headers.TryGetValue("Origin", out string? origin) && origin != "http://" + authority && origin != "http://" + alternate)
                { await RespondAsync(stream, 403, null, token).ConfigureAwait(false); return; }
                if (first.Length != 3 || first[1] != "/mcp") { await RespondAsync(stream, 404, null, token).ConfigureAwait(false); return; }
                if (first[0] == "GET") { await RespondAsync(stream, 200, new JsonObject { ["status"] = "ok", ["name"] = "ExcalidrawZ MCP Server", ["endpoint"] = "/mcp" }, token).ConfigureAwait(false); return; }
                if (first[0] != "POST") { await RespondAsync(stream, 405, null, token).ConfigureAwait(false); return; }
                byte[] bytes;
                if (headers.TryGetValue("Transfer-Encoding", out string? transfer))
                {
                    if (!transfer.Equals("chunked", StringComparison.OrdinalIgnoreCase) || headers.ContainsKey("Content-Length"))
                    { await RespondAsync(stream, 413, null, token).ConfigureAwait(false); return; }
                    bytes = await ReadChunkedAsync(stream, header.AsMemory(end + 4, count - end - 4), token).ConfigureAwait(false);
                }
                else
                {
                    if (!headers.TryGetValue("Content-Length", out string? lengthText) ||
                        !int.TryParse(lengthText, NumberStyles.None, CultureInfo.InvariantCulture, out int length) || length < 0 || length > 8 * 1024 * 1024)
                    { await RespondAsync(stream, 413, null, token).ConfigureAwait(false); return; }
                    bytes = new byte[length]; int buffered = Math.Min(count - end - 4, length);
                    header.AsSpan(end + 4, buffered).CopyTo(bytes);
                    await stream.ReadExactlyAsync(bytes.AsMemory(buffered), token).ConfigureAwait(false);
                }
                JsonNode? result;
                try
                {
                    result = JsonNode.Parse(bytes) is JsonObject request ? await handle(request, token).ConfigureAwait(false)
                        : new JsonObject { ["jsonrpc"] = "2.0", ["id"] = null, ["error"] = new JsonObject { ["code"] = -32600, ["message"] = "Expected a JSON-RPC object." } };
                }
                catch (System.Text.Json.JsonException) { result = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = null, ["error"] = new JsonObject { ["code"] = -32700, ["message"] = "Invalid JSON-RPC request." } }; }
                await RespondAsync(stream, result is null ? 202 : 200, result, token).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or OperationCanceledException or SocketException) { }
        }
    }
    private static async Task<byte[]> ReadChunkedAsync(NetworkStream stream, ReadOnlyMemory<byte> prefix, CancellationToken token)
    {
        int offset = 0;
        async Task<int> ByteAsync()
        {
            if (offset < prefix.Length) return prefix.Span[offset++];
            byte[] one = new byte[1]; await stream.ReadExactlyAsync(one, token).ConfigureAwait(false); return one[0];
        }
        async Task<string> LineAsync()
        {
            StringBuilder line = new();
            while (line.Length <= 1024)
            {
                int value = await ByteAsync().ConfigureAwait(false);
                if (value == '\r') { if (await ByteAsync().ConfigureAwait(false) != '\n') throw new IOException("Invalid chunk terminator."); return line.ToString(); }
                line.Append((char)value);
            }
            throw new IOException("Chunk header too large.");
        }
        using MemoryStream output = new();
        while (true)
        {
            string line = await LineAsync().ConfigureAwait(false);
            if (!int.TryParse(line.Split(';')[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int size) || size < 0 || output.Length + size > 8 * 1024 * 1024)
                throw new IOException("Invalid chunk length.");
            if (size == 0)
            {
                int total = 0; while ((line = await LineAsync().ConfigureAwait(false)).Length > 0) { total += line.Length; if (total > 16 * 1024) throw new IOException("Chunk trailer too large."); }
                return output.ToArray();
            }
            byte[] chunk = new byte[size]; int buffered = Math.Min(prefix.Length - offset, size);
            prefix.Span.Slice(offset, buffered).CopyTo(chunk); offset += buffered;
            await stream.ReadExactlyAsync(chunk.AsMemory(buffered), token).ConfigureAwait(false); await output.WriteAsync(chunk, token).ConfigureAwait(false);
            if (await ByteAsync().ConfigureAwait(false) != '\r' || await ByteAsync().ConfigureAwait(false) != '\n') throw new IOException("Invalid chunk terminator.");
        }
    }
    private static async Task RespondAsync(NetworkStream stream, int status, JsonNode? body, CancellationToken token)
    {
        byte[] bytes = body is null ? [] : Encoding.UTF8.GetBytes(body.ToJsonString());
        string title = status switch { 200 => "OK", 202 => "Accepted", 403 => "Forbidden", 404 => "Not Found", 405 => "Method Not Allowed", _ => "Request Entity Too Large" };
        string header = $"HTTP/1.1 {status.ToString(CultureInfo.InvariantCulture)} {title}\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: {bytes.Length.ToString(CultureInfo.InvariantCulture)}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(header), token).ConfigureAwait(false); await stream.WriteAsync(bytes, token).ConfigureAwait(false);
    }
    public async ValueTask DisposeAsync()
    {
        await cancellation.CancelAsync().ConfigureAwait(false); listener?.Stop();
        if (acceptLoop is not null) await acceptLoop.ConfigureAwait(false);
        Task[] remaining; lock (gate) remaining = clients.ToArray();
        await Task.WhenAll(remaining).ConfigureAwait(false); cancellation.Dispose();
    }
}
