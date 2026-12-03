using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using ExcalidrawZ.Domain.Documents;

namespace ExcalidrawZ.Storage.Mcp;

public sealed record McpPublishedDiagram(string CheckpointId, JsonObject Scene);

public sealed class McpBasicRuntime(string directory, IAtomicDocumentStore writer, Func<JsonArray, JsonObject?, CancellationToken, Task<McpPublishedDiagram>> publish)
{
    public string ReadMe { get; set; } = "Call create_view with a JSON array string of Excalidraw elements. Use read_checkpoint and restoreCheckpoint to edit an existing diagram.";
    public Func<string, CancellationToken, Task<JsonObject?>>? ReadLiveCheckpoint { get; set; }
    public Func<bool>? OptimizedEnabled { get; set; }
    public JsonArray? OptimizedTools { get; set; }
    public string? OptimizedInstructions { get; set; }
    public Func<string, JsonObject, CancellationToken, Task<JsonObject>>? CallOptimized { get; set; }

    public async Task<JsonNode?> HandleAsync(JsonObject request, CancellationToken token = default)
    {
        if (!request.ContainsKey("id")) return null;
        JsonNode? id = request["id"]?.DeepClone();
        try
        {
            if (request["jsonrpc"]?.GetValue<string>() != "2.0") return Error(id, -32600, "Expected JSON-RPC 2.0.");
            string method = request["method"]?.GetValue<string>() ?? "";
            JsonNode result = method switch
            {
                "initialize" => new JsonObject { ["protocolVersion"] = "2025-03-26", ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = false } },
                    ["serverInfo"] = new JsonObject { ["name"] = "ExcalidrawZ", ["version"] = "1.0" }, ["instructions"] = OptimizedEnabled?.Invoke() == true && OptimizedInstructions is not null ? OptimizedInstructions : "Call read_me first. Basic mode creates separate proposal diagrams and does not edit existing files." },
                "ping" => new JsonObject(),
                "tools/list" => new JsonObject { ["tools"] = OptimizedEnabled?.Invoke() == true && OptimizedTools is not null ? OptimizedTools.DeepClone() : Catalog() },
                "tools/call" => await CallAsync(request["params"]?.AsObject() ?? new(), token).ConfigureAwait(false),
                _ => throw new MissingMethodException(method),
            };
            return new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result };
        }
        catch (MissingMethodException exception) { return Error(id, -32601, "Method not found: " + exception.Message); }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or System.Text.Json.JsonException)
        { return Error(id, -32602, exception.Message); }
        catch (Exception exception) { return Error(id, -32603, exception.Message); }
    }

    private async Task<JsonNode> CallAsync(JsonObject parameters, CancellationToken token)
    {
        string name = parameters["name"]?.GetValue<string>() ?? ""; JsonObject arguments = parameters["arguments"]?.AsObject() ?? new();
        if (OptimizedEnabled?.Invoke() == true && CallOptimized is not null && OptimizedTools?.Any(tool => tool?["name"]?.GetValue<string>() == name) == true)
        {
            JsonObject value = await CallOptimized(name, arguments, token).ConfigureAwait(false);
            var result = Text(value.ToJsonString()); result["structuredContent"] = value; return result;
        }
        switch (name)
        {
            case "read_me": return Text(ReadMe);
            case "save_checkpoint":
            {
                string id = Required(arguments, "id"), data = Required(arguments, "data");
                if (Encoding.UTF8.GetByteCount(data) > 5 * 1024 * 1024) throw new ArgumentException("The checkpoint exceeds 5 MB.");
                JsonNode value = JsonNode.Parse(data) ?? throw new ArgumentException("The checkpoint is empty.");
                await writer.WriteAsync(CheckpointPath(id), Encoding.UTF8.GetBytes(value.ToJsonString()), token).ConfigureAwait(false); return Text("Checkpoint saved.");
            }
            case "read_checkpoint":
            {
                JsonNode? data = await ReadCheckpointAsync(Required(arguments, "id"), token).ConfigureAwait(false);
                return data is null ? Text("Checkpoint not found.", true) : Text(data.ToJsonString());
            }
            case "create_view":
            {
                string input = Required(arguments, "elements");
                if (Encoding.UTF8.GetByteCount(input) > 5 * 1024 * 1024) return Text("Elements input exceeds the 5 MB limit.", true);
                JsonArray elements = JsonNode.Parse(input)?.AsArray() ?? throw new ArgumentException("Expected an element array.");
                JsonArray resolved = []; JsonObject? camera = null;
                foreach (var element in elements)
                {
                    if (element is not JsonObject item) throw new ArgumentException("Each element must be an object.");
                    switch (item["type"]?.GetValue<string>())
                    {
                        case "restoreCheckpoint":
                        {
                            JsonNode? stored = await ReadCheckpointAsync(Required(item, "id"), token).ConfigureAwait(false);
                            var previous = stored is JsonArray array ? array : stored?["elements"]?.AsArray();
                            if (previous is null) return Text("Checkpoint not found.", true);
                            foreach (var restored in previous) resolved.Add(restored?.DeepClone()); break;
                        }
                        case "delete":
                        {
                            HashSet<string> ids = Required(item, "ids").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
                            for (int i = resolved.Count - 1; i >= 0; i--) if (ids.Contains(resolved[i]?["id"]?.GetValue<string>() ?? "")) resolved.RemoveAt(i);
                            break;
                        }
                        case "cameraUpdate": camera = item.DeepClone().AsObject(); break;
                        default: resolved.Add(item.DeepClone()); break;
                    }
                }
                McpPublishedDiagram published = await publish(resolved, camera, token).ConfigureAwait(false);
                await writer.WriteAsync(CheckpointPath(published.CheckpointId), Encoding.UTF8.GetBytes(published.Scene.ToJsonString()), token).ConfigureAwait(false);
                JsonObject result = Text($"Diagram displayed. Checkpoint id: \"{published.CheckpointId}\". Use restoreCheckpoint with this id before adding or deleting elements.");
                result["structuredContent"] = new JsonObject { ["checkpointId"] = published.CheckpointId }; return result;
            }
            default: throw new ArgumentException("Unknown tool: " + name);
        }
    }
    private async Task<JsonNode?> ReadCheckpointAsync(string id, CancellationToken token)
    {
        if (ReadLiveCheckpoint is { } read && await read(id, token).ConfigureAwait(false) is { } live) return live;
        string path = CheckpointPath(id); return File.Exists(path) ? JsonNode.Parse(await File.ReadAllTextAsync(path, token).ConfigureAwait(false)) : null;
    }
    private string CheckpointPath(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 200) throw new ArgumentException("Invalid checkpoint identifier.");
        return Path.Combine(directory, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(id))) + ".json");
    }
    private static string Required(JsonObject input, string key) => input[key]?.GetValue<string>() ?? throw new ArgumentException("Missing " + key + ".");
    private static JsonObject Text(string text, bool error = false) => new() { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }), ["isError"] = error };
    private static JsonObject Error(JsonNode? id, int code, string text) => new() { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = code, ["message"] = text } };
    private static JsonArray Catalog()
    {
        JsonArray tools = [];
        foreach (var (name, description, required) in new[]
        {
            ("read_me", "Read the Excalidraw element format guide before drawing.", Array.Empty<string>()),
            ("create_view", "Draw a separate proposal diagram. elements is a JSON array string.", new[] { "elements" }),
            ("save_checkpoint", "Save an edited checkpoint. data is JSON text.", new[] { "id", "data" }),
            ("read_checkpoint", "Read a checkpoint for restoreCheckpoint.", new[] { "id" }),
        })
        {
            JsonObject properties = new(); foreach (string property in required) properties[property] = new JsonObject { ["type"] = "string" };
            tools.Add(new JsonObject { ["name"] = name, ["description"] = description,
                ["inputSchema"] = new JsonObject { ["type"] = "object", ["properties"] = properties, ["required"] = new JsonArray(required.Select(value => JsonValue.Create(value)).ToArray()), ["additionalProperties"] = false } });
        }
        return tools;
    }
}
