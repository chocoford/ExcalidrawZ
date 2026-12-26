using System.Text;
using System.Text.Json.Nodes;

namespace ExcalidrawZ.Storage.Mcp;

public static class McpViewInput
{
    private const int MaximumElementBytes = 5 * 1024 * 1024;
    private const int MaximumElements = 50_000;
    private const int MaximumResourceBytes = 32 * 1024 * 1024;

    public static async Task<(JsonArray Elements, JsonObject? Camera, JsonObject Files)> ResolveAsync(string input,
        Func<string, CancellationToken, Task<JsonNode?>> readCheckpoint, CancellationToken token,
        bool includeCheckpointFiles = false)
    {
        if (Encoding.UTF8.GetByteCount(input) > MaximumElementBytes)
            throw new ArgumentException("Elements input exceeds the 5 MB limit.");
        JsonArray elements = JsonNode.Parse(input) as JsonArray ?? throw new ArgumentException("Expected an element array.");
        JsonArray resolved = [];
        JsonObject? camera = null;
        JsonObject files = [];
        int elementCount = 0;
        long elementBytes = 1, resourceBytes = 0;
        foreach (var element in elements)
        {
            token.ThrowIfCancellationRequested();
            if (element is not JsonObject item) throw new ArgumentException("Each element must be an object.");
            switch (item["type"]?.GetValue<string>())
            {
                case "restoreCheckpoint":
                {
                    string id = item["id"]?.GetValue<string>() ?? throw new ArgumentException("Missing checkpoint id.");
                    JsonNode? checkpoint = await readCheckpoint(id, token).ConfigureAwait(false);
                    var scene = checkpoint as JsonObject;
                    JsonArray previous = checkpoint as JsonArray ?? scene?["elements"] as JsonArray
                        ?? throw new FileNotFoundException("Checkpoint not found.");
                    if (previous.Count > MaximumElements - elementCount)
                        throw new ArgumentException("The resolved drawing contains too many elements.");
                    foreach (var restored in previous) AddElement(restored);
                    if (includeCheckpointFiles && scene?["files"] is JsonObject resources)
                    {
                        foreach (var (fileId, resource) in resources)
                        {
                            token.ThrowIfCancellationRequested();
                            resourceBytes += Encoding.UTF8.GetByteCount(fileId) + JsonSize(resource);
                            if (resourceBytes > MaximumResourceBytes)
                                throw new ArgumentException("The restored drawing resources exceed the 32 MB limit.");
                            files[fileId] = resource?.DeepClone();
                        }
                    }
                    break;
                }
                case "delete":
                {
                    string ids = item["ids"]?.GetValue<string>() ?? throw new ArgumentException("Missing ids.");
                    var deleted = ids.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
                    for (int i = resolved.Count - 1; i >= 0; i--)
                    {
                        token.ThrowIfCancellationRequested();
                        if (deleted.Contains(resolved[i]?["id"]?.GetValue<string>() ?? "")) resolved.RemoveAt(i);
                    }
                    break;
                }
                case "cameraUpdate":
                    camera = item.DeepClone().AsObject();
                    break;
                default:
                    AddElement(item);
                    break;
            }
        }
        return (resolved, camera, files);

        void AddElement(JsonNode? item)
        {
            token.ThrowIfCancellationRequested();
            if (++elementCount > MaximumElements)
                throw new ArgumentException("The resolved drawing contains too many elements.");
            elementBytes += JsonSize(item);
            if (elementBytes > MaximumElementBytes)
                throw new ArgumentException("The resolved drawing exceeds the 5 MB limit.");
            resolved.Add(item?.DeepClone());
        }
    }

    private static int JsonSize(JsonNode? node) => Encoding.UTF8.GetByteCount(node?.ToJsonString() ?? "null") + 1;
}
