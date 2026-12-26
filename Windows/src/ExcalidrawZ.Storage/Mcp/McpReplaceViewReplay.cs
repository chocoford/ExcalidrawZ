using System.Text.Json.Nodes;

namespace ExcalidrawZ.Storage.Mcp;

/// <summary>Replays the last 32 successful macOS-style replace_view updates, scoped to their drawing.</summary>
public sealed class McpReplaceViewReplay : IAsyncDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly Dictionary<(string File, string Update), JsonObject> results = new();
    private readonly Queue<(string File, string Update)> order = new();

    public async ValueTask DisposeAsync()
    {
        await gate.WaitAsync().ConfigureAwait(false);
        gate.Dispose();
    }

    public async Task<JsonObject> RunAsync(string file, string? clientUpdateId, Func<CancellationToken, Task> authorize,
        Func<CancellationToken, Task<JsonObject>> apply, CancellationToken token = default)
    {
        // The callbacks operate on the active canvas and retain its UI context.
        await gate.WaitAsync(token);
        try
        {
            await authorize(token);
            var key = (file, Update: clientUpdateId?.Trim() ?? "");
            if (!results.TryGetValue(key, out var outcome))
            {
                var result = await apply(token);
                outcome = new()
                {
                    ["appFileHistoryCheckpointStatus"] = result["appFileHistoryCheckpointStatus"]?.DeepClone() ?? JsonValue.Create("unavailable"),
                };
                if (result["appCheckpointWarning"] is { } warning) outcome["appCheckpointWarning"] = warning.DeepClone();
                if (key.Update.Length > 0)
                {
                    results.Add(key, outcome);
                    order.Enqueue(key);
                    if (order.Count > 32) results.Remove(order.Dequeue());
                }
            }

            var response = outcome.DeepClone().AsObject();
            if (clientUpdateId is not null) response["clientUpdateId"] = clientUpdateId;
            return response;
        }
        finally { gate.Release(); }
    }
}
