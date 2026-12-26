using System.Text.Json;

namespace ExcalidrawZ.Canvas.Bridge;

/// <summary>Correlates ordinary requests for one canvas host; unsolicited events and streams stay with their owner.</summary>
public sealed class CanvasClient(Action<BridgeMessage> send) : IDisposable
{
    private sealed record PendingRequest(string ResponseEvent, TaskCompletionSource<JsonElement> Completion);

    private readonly object gate = new();
    private readonly Action<BridgeMessage> sendMessage = send ?? throw new ArgumentNullException(nameof(send));
    private readonly Dictionary<string, PendingRequest> requests = new(StringComparer.Ordinal);
    private bool isDisposed;

    public async Task<JsonElement> RequestAsync(
        BridgeMessage message,
        string responseEvent,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentException.ThrowIfNullOrWhiteSpace(responseEvent);
        cancellationToken.ThrowIfCancellationRequested();
        TaskCompletionSource<JsonElement> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(isDisposed, this);
            requests.Add(message.MessageId, new PendingRequest(responseEvent, completion));
        }

        try
        {
            sendMessage(message);
            return await completion.Task.WaitAsync(timeout, cancellationToken);
        }
        finally
        {
            lock (gate) requests.Remove(message.MessageId);
        }
    }

    public bool TryHandleReply(BridgeMessage message)
    {
        PendingRequest? request;
        lock (gate)
        {
            if (message.CorrelationId is not { } id || !requests.TryGetValue(id, out request)) return false;
        }
        if (message.EventName == BridgeEvents.BridgeError)
        {
            string error = message.Payload.TryGetProperty("message", out JsonElement value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()! : "Canvas bridge failed.";
            request.Completion.TrySetException(new InvalidOperationException(error));
        }
        else if (message.EventName == request.ResponseEvent) request.Completion.TrySetResult(message.Payload);
        else return false;
        return true;
    }

    public void FailPending(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        PendingRequest[] pending;
        lock (gate) pending = requests.Values.ToArray();
        foreach (PendingRequest request in pending) request.Completion.TrySetException(exception);
    }

    public void Dispose()
    {
        PendingRequest[] pending;
        lock (gate)
        {
            if (isDisposed) return;
            isDisposed = true;
            pending = requests.Values.ToArray();
            requests.Clear();
        }
        foreach (PendingRequest request in pending) request.Completion.TrySetCanceled();
    }
}
