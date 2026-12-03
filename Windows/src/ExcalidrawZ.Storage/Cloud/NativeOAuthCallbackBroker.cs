using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;

namespace ExcalidrawZ.Storage.Cloud;

public enum NativeOAuthCallbackStatus { Accepted, Cancelled, Invalid, Expired, Failed }
public sealed record NativeOAuthCallbackNotification(NativeOAuthCallbackStatus Status);

/// <summary>Routes a protocol activation to its original process without starting another editor window.</summary>
public sealed class NativeOAuthCallbackBroker : IAsyncDisposable
{
    private sealed record Pending(Uri Redirect, TaskCompletionSource<Uri> Completion);
    private readonly ConcurrentDictionary<string, Pending> pending = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource lifetime = new();
    private readonly Task listener;
    private readonly string instanceId = Environment.ProcessId.ToString(CultureInfo.InvariantCulture) + "." + RandomPart(16);
    private volatile Exception? listenerFailure;
    private int disposed;
    public event EventHandler<NativeOAuthCallbackNotification>? CallbackReceived;

    public NativeOAuthCallbackBroker()
    {
        // Bind before opening any browser, so an immediate redirect cannot race registration.
        var pipe = CreateServer();
        listener = ListenAsync(pipe);
    }

    public string CreateState() => instanceId + "." + RandomPart(32);

    public async Task<Uri> ReceiveAsync(Uri authorizationUri, Uri expectedRedirect, string state,
        Func<Uri, Task> openBrowser, CancellationToken token = default)
    {
        ObjectDisposedException.ThrowIf(disposed != 0, this);
        OAuthCallbackUri.ValidateRedirect(expectedRedirect);
        if (!OAuthCallbackUri.IsNative(expectedRedirect) || !state.StartsWith(instanceId + ".", StringComparison.Ordinal)) throw new ArgumentException("Invalid native authorization session.");
        Pending request = new(expectedRedirect, new(TaskCreationOptions.RunContinuationsAsynchronously));
        if (!pending.TryAdd(state, request)) throw new InvalidOperationException("An authorization request already uses this state.");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
        try
        {
            if (listenerFailure is { } failure) throw new IOException("The authorization callback receiver stopped. Restart the app and try again.", failure);
            cancellation.Token.ThrowIfCancellationRequested();
            await openBrowser(authorizationUri).ConfigureAwait(false);
            return await request.Completion.Task.WaitAsync(cancellation.Token).ConfigureAwait(false);
        }
        finally { pending.TryRemove(state, out _); }
    }

    public bool TryReceive(Uri callback)
    {
        if (!TryGetOwner(callback, out string? owner, out _, out string? state) || owner != instanceId)
            return false;
        if (!pending.TryGetValue(state!, out var request))
        { Notify(NativeOAuthCallbackStatus.Expired); return true; }
        if (!OAuthCallbackUri.Matches(callback, request.Redirect, state!))
        { Notify(NativeOAuthCallbackStatus.Invalid); return true; }
        if (!pending.TryRemove(state!, out _)) { Notify(NativeOAuthCallbackStatus.Expired); return true; }
        var fields = OAuthCallbackUri.ReadQuery(callback);
        NativeOAuthCallbackStatus status = fields.TryGetValue("error", out string? error)
            ? error == "access_denied" ? NativeOAuthCallbackStatus.Cancelled : NativeOAuthCallbackStatus.Failed
            : NativeOAuthCallbackStatus.Accepted;
        Notify(status); request.Completion.TrySetResult(callback); return true;
    }

    public static bool IsAuthorizationCallback(Uri uri) => TryGetOwner(uri, out _, out _, out _);

    public static async Task<bool> ForwardAsync(Uri callback, Action<int>? grantForeground = null, CancellationToken token = default)
    {
        if (!TryGetOwner(callback, out string? owner, out int processId, out _)) return false;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            using NamedPipeClientStream pipe = new(".", PipeName(owner!), PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(timeout.Token).ConfigureAwait(false);
            string handshake = await ReadFrameAsync(pipe, timeout.Token).ConfigureAwait(false);
            if (!int.TryParse(handshake, CultureInfo.InvariantCulture, out int serverProcess) || serverProcess != processId) return false;
            grantForeground?.Invoke(serverProcess);
            await WriteFrameAsync(pipe, callback.AbsoluteUri, timeout.Token).ConfigureAwait(false);
            return await ReadFrameAsync(pipe, timeout.Token).ConfigureAwait(false) == "delivered";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return false; }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return false; }
    }

    private NamedPipeServerStream CreateServer() => new(PipeName(instanceId), PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    private async Task ListenAsync(NamedPipeServerStream first)
    {
        NamedPipeServerStream? next = first;
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                using var pipe = next ?? CreateServer(); next = null;
                await pipe.WaitForConnectionAsync(lifetime.Token).ConfigureAwait(false);
                using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token); requestTimeout.CancelAfter(TimeSpan.FromSeconds(5));
                try
                {
                    await WriteFrameAsync(pipe, Environment.ProcessId.ToString(CultureInfo.InvariantCulture), requestTimeout.Token).ConfigureAwait(false);
                    string value = await ReadFrameAsync(pipe, requestTimeout.Token).ConfigureAwait(false);
                    bool delivered = Uri.TryCreate(value, UriKind.Absolute, out var callback) && TryReceive(callback);
                    await WriteFrameAsync(pipe, delivered ? "delivered" : "rejected", requestTimeout.Token).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is IOException or OperationCanceledException or ArgumentException) { }
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception exception)
        {
            listenerFailure = exception;
            foreach (var request in pending.Values) request.Completion.TrySetException(new IOException("The authorization callback receiver stopped. Restart the app and try again.", exception));
        }
        finally { next?.Dispose(); }
    }

    private void Notify(NativeOAuthCallbackStatus status)
    {
        try { CallbackReceived?.Invoke(this, new(status)); }
        catch (Exception) { /* UI observers cannot prevent a validated callback from completing. */ }
    }

    private static bool TryGetOwner(Uri uri, out string? owner, out int processId, out string? state)
    {
        owner = state = null; processId = 0;
        if (!OAuthCallbackUri.IsNative(uri) || uri.AbsoluteUri.Length > OAuthCallbackUri.MaximumLength || uri.Fragment.Length > 0) return false;
        try
        {
            if (!OAuthCallbackUri.ReadQuery(uri).TryGetValue("state", out state)) return false;
            string[] parts = state.Split('.');
            if (parts.Length != 3 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out processId) || processId <= 0 ||
                parts[1].Length != 22 || parts[2].Length != 43 || parts.Skip(1).Any(part => part.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('-' or '_')))) return false;
            owner = parts[0] + "." + parts[1]; return true;
        }
        catch (ArgumentException) { return false; }
    }

    private static string PipeName(string owner) => "ExcalidrawZ.OAuth." + owner;
    private static string RandomPart(int bytes) => Convert.ToBase64String(RandomNumberGenerator.GetBytes(bytes)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    private static async Task WriteFrameAsync(Stream stream, string value, CancellationToken token)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value); if (bytes.Length > 64 * 1024) throw new IOException("The authorization callback is too large.");
        byte[] length = new byte[4]; BinaryPrimitives.WriteInt32LittleEndian(length, bytes.Length);
        await stream.WriteAsync(length, token).ConfigureAwait(false); await stream.WriteAsync(bytes, token).ConfigureAwait(false); await stream.FlushAsync(token).ConfigureAwait(false);
    }
    private static async Task<string> ReadFrameAsync(Stream stream, CancellationToken token)
    {
        byte[] length = new byte[4]; await stream.ReadExactlyAsync(length, token).ConfigureAwait(false); int size = BinaryPrimitives.ReadInt32LittleEndian(length);
        if (size is < 1 or > 64 * 1024) throw new IOException("The authorization callback is invalid.");
        byte[] bytes = new byte[size]; await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false); return Encoding.UTF8.GetString(bytes);
    }
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        await lifetime.CancelAsync().ConfigureAwait(false);
        foreach (var request in pending.Values) request.Completion.TrySetCanceled();
        await listener.ConfigureAwait(false); pending.Clear(); lifetime.Dispose();
    }
}
