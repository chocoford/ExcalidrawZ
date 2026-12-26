using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text.Json;
using System.Threading.Channels;

namespace ExcalidrawZ.Storage.Viewer;

public sealed record ViewerMessage(string Kind, JsonElement Payload)
{
    public static ViewerMessage Create(string kind, object payload) => new(kind, JsonSerializer.SerializeToElement(payload));
}

/// <summary>Same-user duplex relay, with lossless control/scene frames and a single latest pointer.</summary>
public interface IViewerPeer { bool Send(ViewerMessage message); }
public sealed class ViewerPipe : IAsyncDisposable, IViewerPeer
{
    private const int MaximumFrameBytes = 64 * 1024 * 1024;
    private readonly PipeStream stream;
    private readonly CancellationTokenSource lifetime = new();
    private readonly Channel<ViewerMessage> controls = Channel.CreateBounded<ViewerMessage>(new BoundedChannelOptions(32) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
    private readonly SemaphoreSlim signal = new(0);
    private readonly object lifecycleSync = new();
    private ViewerMessage? pointer;
    private Task reading = Task.CompletedTask, writing = Task.CompletedTask;
    private bool started;
    private int disposed;
    public event Action<ViewerMessage>? Received;
    public event Action? Disconnected;
    public ViewerPipe(PipeStream stream) => this.stream = stream;
    public void Start()
    {
        lock (lifecycleSync)
        {
            if (started || disposed != 0) return;
            started = true;
            // A peer can already have disconnected. Publish both tasks before its callback can dispose them.
            reading = Task.Run(ReadAsync);
            writing = Task.Run(WriteAsync);
        }
    }
    public bool Send(ViewerMessage message)
    {
        if (Volatile.Read(ref disposed) != 0 || lifetime.IsCancellationRequested) return false;
        if (message.Kind == "pointer") { if (Interlocked.Exchange(ref pointer, message) is not null) return true; }
        else if (!controls.Writer.TryWrite(message)) { _ = lifetime.CancelAsync(); return false; }
        try { signal.Release(); return true; } catch (ObjectDisposedException) { return false; }
    }
    private async Task ReadAsync()
    {
        try
        {
            byte[] header = new byte[4];
            while (!lifetime.IsCancellationRequested)
            {
                await stream.ReadExactlyAsync(header, lifetime.Token).ConfigureAwait(false);
                int length = BinaryPrimitives.ReadInt32LittleEndian(header);
                if (length is <= 0 or > MaximumFrameBytes) throw new InvalidDataException("Invalid Viewer frame size.");
                byte[] bytes = new byte[length]; await stream.ReadExactlyAsync(bytes, lifetime.Token).ConfigureAwait(false);
                var message = JsonSerializer.Deserialize<ViewerMessage>(bytes) ?? throw new InvalidDataException("Missing Viewer message.");
                if (string.IsNullOrEmpty(message.Kind) || message.Kind.Length > 32 || message.Payload.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Invalid Viewer message.");
                Received?.Invoke(message);
            }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or OperationCanceledException or ObjectDisposedException or JsonException) { }
        finally { await lifetime.CancelAsync().ConfigureAwait(false); Disconnected?.Invoke(); }
    }
    private async Task WriteAsync()
    {
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                await signal.WaitAsync(lifetime.Token).ConfigureAwait(false);
                while (controls.Reader.TryRead(out var message)) await WriteFrameAsync(message).ConfigureAwait(false);
                if (Interlocked.Exchange(ref pointer, null) is { } latest) await WriteFrameAsync(latest).ConfigureAwait(false);
            }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or OperationCanceledException or ObjectDisposedException or JsonException) { }
        finally { await lifetime.CancelAsync().ConfigureAwait(false); }
    }
    private async Task WriteFrameAsync(ViewerMessage message)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(message);
        if (bytes.Length > MaximumFrameBytes) throw new InvalidDataException("The Viewer scene exceeds its transport limit.");
        byte[] header = new byte[4]; BinaryPrimitives.WriteInt32LittleEndian(header, bytes.Length);
        await stream.WriteAsync(header, lifetime.Token).ConfigureAwait(false); await stream.WriteAsync(bytes, lifetime.Token).ConfigureAwait(false);
        await stream.FlushAsync(lifetime.Token).ConfigureAwait(false);
    }
    public static async Task<ViewerPipe?> ConnectAsync(string name, CancellationToken token = default)
    {
        NamedPipeClientStream client = new(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try { await client.ConnectAsync(300, token).ConfigureAwait(false); return new(client); }
        catch (Exception error) when (error is TimeoutException or IOException) { await client.DisposeAsync().ConfigureAwait(false); return null; }
        catch { await client.DisposeAsync().ConfigureAwait(false); throw; }
    }
    public async ValueTask DisposeAsync()
    {
        Task workers;
        lock (lifecycleSync)
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            workers = Task.WhenAll(reading, writing);
        }
        await lifetime.CancelAsync().ConfigureAwait(false); stream.Dispose();
        try { await workers.ConfigureAwait(false); }
        finally { signal.Dispose(); lifetime.Dispose(); }
    }
}

public sealed class ViewerPipeServer(string name) : IAsyncDisposable
{
    private readonly CancellationTokenSource lifetime = new();
    private readonly List<ViewerPipe> peers = [];
    private Task listening = Task.CompletedTask;
    public event Action<ViewerPipe>? Connected;
    public void Start() => listening = ListenAsync();
    private async Task ListenAsync()
    {
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                NamedPipeServerStream server = new(name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                try { await server.WaitForConnectionAsync(lifetime.Token).ConfigureAwait(false); }
                catch { await server.DisposeAsync().ConfigureAwait(false); throw; }
                ViewerPipe peer = new(server); lock (peers) peers.Add(peer);
                peer.Disconnected += () => { lock (peers) peers.Remove(peer); _ = peer.DisposeAsync().AsTask(); };
                Connected?.Invoke(peer); peer.Start();
            }
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or ObjectDisposedException) { }
    }
    public async ValueTask DisposeAsync()
    {
        await lifetime.CancelAsync().ConfigureAwait(false); await listening.ConfigureAwait(false);
        ViewerPipe[] connections; lock (peers) connections = peers.ToArray();
        foreach (var peer in connections) await peer.DisposeAsync().ConfigureAwait(false);
        lifetime.Dispose();
    }
}
