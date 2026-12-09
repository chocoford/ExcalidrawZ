using System.Text.Json.Nodes;
using ExcalidrawZ.Storage.AI;

namespace ExcalidrawZ.Storage.Mcp;

public sealed record McpOptimizedContract(JsonArray Tools, string Instructions, string ReadMe)
{
    public static McpOptimizedContract Load(string directory, IReadOnlySet<string> implementedTools)
    {
        var resources = new AppleAiToolResources(directory);
        var catalog = resources.LoadOptimizedCatalog();
        var tools = catalog.OfType<JsonObject>().Where(tool => implementedTools.Contains(tool["name"]!.GetValue<string>()));
        var advertised = new JsonArray(tools.Select(tool => tool.DeepClone()).ToArray());
        if (!implementedTools.SetEquals(advertised.Select(tool => tool!["name"]!.GetValue<string>())))
            throw new InvalidDataException("The original macOS catalog is missing a supported Optimized MCP tool.");
        return new(advertised, resources.LoadOptimizedInstructions(), resources.LoadOptimizedReadMe());
    }
}
