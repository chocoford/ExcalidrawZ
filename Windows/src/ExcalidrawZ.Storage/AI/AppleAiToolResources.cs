using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ExcalidrawZ.Storage.Documents;

namespace ExcalidrawZ.Storage.AI;

/// <summary>Owner-supplied original resources, separate from a validated executable tool registry.</summary>
public sealed class AppleAiToolResources
{
    private const string AiRoot = "ExcalidrawZ/SidebarTrailing/AIChat/Tools/";
    private const string McpRoot = "ExcalidrawZ/Utils/MCP/Optimized/Resources/";
    private static readonly Dictionary<string, string> SchemaPaths = new(StringComparer.Ordinal)
    {
        ["read_file"] = "ReadFileTool/ReadFileToolSchema.json",
        ["adjust_elements"] = "AdjustElementsTool/AdjustElementsToolSchema.json",
        ["insert_math"] = "InsertMathTool/InsertMathToolSchema.json",
        ["navigate_canvas"] = "NavigateCanvasTool/NavigateCanvasToolSchema.json",
    };
    private readonly string root;
    private readonly Dictionary<string, (long Size, string Hash)> files = new(StringComparer.Ordinal);
    public string SourceCommit { get; }

    public AppleAiToolResources(string contractsDirectory)
    {
        root = Path.Combine(contractsDirectory, "Apple");
        using var metadata = JsonDocument.Parse(File.ReadAllBytes(ContainedStoragePath.Resolve(root, "source.json")));
        if (metadata.RootElement.GetProperty("schemaVersion").GetInt32() != 1) throw new InvalidDataException("Unsupported Apple resource manifest.");
        SourceCommit = metadata.RootElement.GetProperty("gitBaseCommit").GetString() ?? "";
        if (SourceCommit.Length != 40 || SourceCommit.Any(value => !Uri.IsHexDigit(value))) throw new InvalidDataException("Invalid Apple resource provenance.");
        foreach (var file in metadata.RootElement.GetProperty("files").EnumerateArray())
        {
            string path = file.GetProperty("path").GetString() ?? "";
            _ = ContainedStoragePath.Resolve(root, path);
            long size = file.GetProperty("size").GetInt64(); string hash = file.GetProperty("sha256").GetString() ?? "";
            if (size is < 1 or > 8 * 1024 * 1024 || hash.Length != 64 || hash.Any(value => !Uri.IsHexDigit(value)) || !files.TryAdd(path, (size, hash)))
                throw new InvalidDataException("Invalid Apple resource entry.");
        }
    }

    public JsonObject LoadAiSchema(string tool)
    {
        if (!SchemaPaths.TryGetValue(tool, out string? path)) throw new ArgumentException("This tool has no original JSON schema in the supplement.", nameof(tool));
        var schema = Object(AiRoot + path);
        if (schema["type"]?.GetValue<string>() != "object") throw new InvalidDataException("Expected an object tool schema.");
        return schema;
    }
    public string LoadDrawingDescription() => Text(AiRoot + "AdjustElementsTool/AdjustElementsToolDescription.md");
    public string LoadOptimizedInstructions() => Text(McpRoot + "ExcalidrawMCPOptimizedInstructions.md");
    public string LoadOptimizedReadMe() => Text(McpRoot + "ExcalidrawMCPOptimizedReadMe.md");

    /// <summary>Original MCP registry only; callers must separately verify every native executor.</summary>
    public JsonArray LoadOptimizedCatalog()
    {
        var schemas = Object(McpRoot + "ExcalidrawMCPOptimizedSchemas.json");
        var descriptions = Object(McpRoot + "ExcalidrawMCPOptimizedToolDescriptions.json");
        if (schemas.Count == 0 || !schemas.Select(pair => pair.Key).ToHashSet(StringComparer.Ordinal).SetEquals(descriptions.Select(pair => pair.Key)))
            throw new InvalidDataException("Optimized schemas and descriptions do not describe the same tools.");
        JsonArray tools = [];
        foreach (var (name, value) in schemas)
        {
            if (value is not JsonObject schema || schema["type"]?.GetValue<string>() != "object" || descriptions[name]?.GetValue<string>() is not { Length: > 0 } description)
                throw new InvalidDataException("Invalid original Optimized tool contract.");
            tools.Add(new JsonObject { ["name"] = name, ["description"] = description, ["inputSchema"] = schema.DeepClone() });
        }
        return tools;
    }
    private JsonObject Object(string relative) => JsonNode.Parse(Read(relative)) as JsonObject ?? throw new InvalidDataException("Expected a JSON object resource.");
    private string Text(string relative) => Encoding.UTF8.GetString(Read(relative));
    private byte[] Read(string relative)
    {
        if (!files.TryGetValue(relative, out var entry)) throw new InvalidDataException("The original resource is missing from its manifest.");
        string path = ContainedStoragePath.Resolve(root, relative);
        if (new FileInfo(path).Length != entry.Size) throw new InvalidDataException("The original resource size changed.");
        byte[] bytes = File.ReadAllBytes(path);
        if (!Convert.ToHexString(SHA256.HashData(bytes)).Equals(entry.Hash, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("The original resource hash changed.");
        return bytes;
    }
}
