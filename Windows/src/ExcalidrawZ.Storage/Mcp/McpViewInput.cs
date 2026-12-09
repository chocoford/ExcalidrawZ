using System.Text;
using System.Text.Json.Nodes;

namespace ExcalidrawZ.Storage.Mcp;

public static class McpViewInput
{
    public static async Task<(JsonArray Elements, JsonObject? Camera)> ResolveAsync(string input,
        Func<string, CancellationToken, Task<JsonArray?>> readCheckpoint, CancellationToken token)
    {
        if (Encoding.UTF8.GetByteCount(input) > 5 * 1024 * 1024)
            throw new ArgumentException("Elements input exceeds the 5 MB limit.");
        JsonArray elements = JsonNode.Parse(input) as JsonArray ?? throw new ArgumentException("Expected an element array.");
        JsonArray resolved = [];
        JsonObject? camera = null;
        foreach (var element in elements)
        {
            token.ThrowIfCancellationRequested();
            if (element is not JsonObject item) throw new ArgumentException("Each element must be an object.");
            switch (item["type"]?.GetValue<string>())
            {
                case "restoreCheckpoint":
                {
                    string id = item["id"]?.GetValue<string>() ?? throw new ArgumentException("Missing checkpoint id.");
                    var previous = await readCheckpoint(id, token).ConfigureAwait(false) ?? throw new FileNotFoundException("Checkpoint not found.");
                    foreach (var restored in previous) resolved.Add(restored?.DeepClone());
                    break;
                }
                case "delete":
                {
                    string ids = item["ids"]?.GetValue<string>() ?? throw new ArgumentException("Missing ids.");
                    var deleted = ids.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
                    for (int i = resolved.Count - 1; i >= 0; i--)
                        if (deleted.Contains(resolved[i]?["id"]?.GetValue<string>() ?? "")) resolved.RemoveAt(i);
                    break;
                }
                case "cameraUpdate":
                    camera = item.DeepClone().AsObject();
                    break;
                default:
                    resolved.Add(item.DeepClone());
                    break;
            }
        }
        return (resolved, camera);
    }
}
