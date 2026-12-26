using System.Text.Json.Nodes;
namespace ExcalidrawZ.Storage.AI;

/// <summary>Load canonical Apple contracts without reducing oneOf/$defs or inventing private tool schemas.</summary>
public static class AiToolContracts
{
    public const string AiFile = "macos-ai-tools.json";
    public const string McpFile = "macos-optimized-mcp-tools.json";
    public const string McpInstructions = "macos-optimized-mcp-instructions.md";
    public static bool AiAvailable(string directory) => File.Exists(Path.Combine(directory, AiFile));
    public static bool BasicAvailable(string directory) => File.Exists(Path.Combine(directory, "Apple", "source.json"));
    public static bool McpAvailable(string directory) => File.Exists(Path.Combine(directory, McpFile)) && File.Exists(Path.Combine(directory, McpInstructions));

    public static JsonArray LoadBasic(string directory, bool edits, bool files)
    {
        var definitions = AiToolCatalog.Create(edits, files);
        var resources = new AppleAiToolResources(directory);
        JsonArray tools = [new JsonObject
        {
            ["name"] = "read_me",
            ["description"] = "Read the Basic MCP drawing element guide before drawing.",
            ["parameters"] = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() },
        }];
        foreach (var tool in definitions.OfType<JsonObject>())
        {
            string name = tool["name"]!.GetValue<string>();
            if (name is "web_search" or "web_fetch") continue;
            var definition = tool.DeepClone().AsObject();
            if (name is "read_file" or "adjust_elements" or "navigate_canvas" or "insert_math")
                definition["parameters"] = resources.LoadAiSchema(name);
            if (name == "adjust_elements") definition["description"] = resources.LoadDrawingDescription();
            tools.Add(definition);
        }
        return tools;
    }
    public static JsonArray LoadAi(string directory, bool edits, bool files)
    {
        var all = Load(Path.Combine(directory, AiFile), "parameters");
        var expected = AiToolCatalog.Create(true, true).Select(item => item!["name"]!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
        if (!expected.SetEquals(all.Select(item => item!["name"]!.GetValue<string>()))) throw new InvalidDataException("The canonical AI contracts do not match the macOS tool registry.");
        var allowed = AiToolCatalog.Create(edits, files).Select(item => item!["name"]!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
        return new JsonArray(all.Where(item => allowed.Contains(item!["name"]!.GetValue<string>())).Select(item => item!.DeepClone()).ToArray());
    }
    public static JsonArray LoadMcp(string directory, IReadOnlySet<string> supported)
    {
        var tools = Load(Path.Combine(directory, McpFile), "inputSchema");
        if (tools.Any(item => !supported.Contains(item!["name"]!.GetValue<string>()))) throw new InvalidDataException("The canonical MCP contract contains a tool whose Windows implementation is not ready.");
        return tools;
    }
    private static JsonArray Load(string path, string schemaKey)
    {
        if (new FileInfo(path).Length > 8 * 1024 * 1024) throw new InvalidDataException("The tool contract file is too large.");
        var root = JsonNode.Parse(File.ReadAllText(path));
        var tools = root as JsonArray ?? root?["tools"] as JsonArray ?? throw new InvalidDataException("Expected a canonical tool array.");
        HashSet<string> names = new(StringComparer.Ordinal);
        foreach (var item in tools)
        {
            if (item is not JsonObject tool || tool["name"] is not JsonValue name || !name.TryGetValue<string>(out string? id) || string.IsNullOrWhiteSpace(id) || !names.Add(id) ||
                tool["description"]?.GetValue<string>() is not { Length: > 0 } || tool[schemaKey] is not JsonObject schema || schema["type"]?.GetValue<string>() != "object")
                throw new InvalidDataException("Invalid or duplicate canonical tool definition.");
        }
        return tools.Count > 0 ? tools : throw new InvalidDataException("The tool contract is empty.");
    }
}
