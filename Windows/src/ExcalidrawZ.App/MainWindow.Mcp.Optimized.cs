using System.Text.Json.Nodes;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Storage.AI;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private static readonly string[] OptimizedMcpAliases = ["get_app_context", "read_view", "replace_view", "list_files", "get_current_file_checkpoints", "create_file", "create_local_file", "open_file", "open_local_file"];
    private static JsonArray CreateOptimizedMcpCatalog()
    {
        string directory = PrivateServiceConfiguration.ToolContractsDirectory;
        if (!AiToolContracts.McpAvailable(directory)) return [];
        var supported = AiToolCatalog.Create(true, true).Select(item => item!["name"]!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
        supported.Remove("final_answer");
        supported.UnionWith(OptimizedMcpAliases);
        return AiToolContracts.LoadMcp(directory, supported);
    }
    private async Task<JsonObject> ExecuteOptimizedMcpAsync(string name, JsonObject args, CancellationToken token)
    {
        if (!preferencesService.Preferences.McpOptimized || !subscriptionEntitlements.CanUseOptimizedMcpServices)
            throw new UnauthorizedAccessException("Optimized MCP requires an eligible plan.");
        if (name is "create_file" or "create_local_file")
        {
            string folder = name == "create_file" ? defaultGroupPath : aiFileIds.GetValueOrDefault(RequiredAi(args, "folder_id")) ?? throw new ArgumentException("Unknown folder identifier.");
            if (name == "create_local_file" && FindLinkedFolderRoot(folder) is null) throw new UnauthorizedAccessException("The folder is no longer linked.");
            string path = (await defaultLibraryDocuments.CreateFromDocumentAsync(ExcalidrawDocument.CreateEmpty(), folder, token)).Path;
            LoadDefaultLibraryDocuments(); await RefreshLinkedDocumentFolderAsync(path); await OpenDocumentAsync(path); return new() { ["id"] = AiFileId(path), ["message"] = "Drawing created" };
        }
        if (name is "open_file" or "open_local_file")
        {
            string path = ResolveAiFile(args, files: true, currentDocumentPath); await EnsureAiFileAllowedAsync(path, token);
            await OpenDocumentAsync(path); return new() { ["message"] = "Drawing opened" };
        }
        if (name == "replace_view")
        {
            if (currentDocumentPath is not { } path || CurrentInsertContext is not { } context) throw new InvalidOperationException("Open a drawing first.");
            await EnsureAiFileAllowedAsync(path, token); JsonObject snapshot = await AiSnapshotAsync(token); JsonArray ops = [];
            foreach (var element in snapshot["elements"]!.AsArray().OfType<JsonObject>().Where(item => item["isDeleted"]?.GetValue<bool>() != true))
                ops.Add(new JsonObject { ["op"] = "delete", ["id"] = element["id"]!.DeepClone() });
            if (ops.Count > 199) throw new InvalidOperationException("Use adjust_elements for large scenes.");
            ops.Add(new JsonObject { ["op"] = "add", ["elements"] = args["elements"]?.DeepClone() ?? throw new ArgumentException("Missing elements.") });
            await ApplyAiOperationsAsync(path, context, ops, mcp: true, token); return new() { ["message"] = "Scene replaced" };
        }
        string mapped = name switch { "get_app_context" => "get_current_file", "read_view" => "read_file", "list_files" => "list_all_files", "get_current_file_checkpoints" => "query_file_history", _ => name };
        return await ExecuteAiToolAsync(mapped, args, currentDocumentPath, CurrentInsertContext, edits: true, files: true, mcp: true, token);
    }
}
