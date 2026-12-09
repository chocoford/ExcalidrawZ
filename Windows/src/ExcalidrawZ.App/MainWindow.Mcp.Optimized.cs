using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using ExcalidrawZ.App.ViewModels;
using ExcalidrawZ.Canvas.Bridge;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Storage.Documents;
using ExcalidrawZ.Storage.Mcp;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private readonly McpReplaceViewReplay mcpReplaceViewReplay = new();
    private static readonly HashSet<string> OptimizedMcpTools = new(StringComparer.Ordinal)
    {
        "read_me", "get_app_context", "get_current_file", "file_access_status",
        "list_groups", "list_files", "list_local_folders", "list_local_files",
        "create_file", "create_local_file", "open_file", "open_local_file",
        "read_view", "read_file", "read_canvas_image", "navigate_canvas", "export",
        "get_current_file_checkpoints", "rename_file", "restore_file_history",
        "set_canvas_preferences", "replace_view", "adjust_elements", "insert_math",
        "list_libraries", "list_library_items", "query_library_item", "add_library_item_to_canvas",
    };

    private void ConfigureOptimizedMcp(McpBasicRuntime runtime)
    {
        if (runtime.OptimizedTools is not null) return;
        var contract = McpOptimizedContract.Load(PrivateServiceConfiguration.ToolContractsDirectory, OptimizedMcpTools);
        runtime.OptimizedTools = contract.Tools;
        runtime.OptimizedInstructions = contract.Instructions;
        runtime.OptimizedReadMe = contract.ReadMe;
        runtime.CallOptimized = (name, arguments, token) => OnUiAsync(() => ExecuteOptimizedMcpAsync(name, arguments, token), token);
        runtime.OptimizedEnabled = () => preferencesService.Preferences.McpOptimized && subscriptionEntitlements.CanUseOptimizedMcpServices;
    }

    private async Task<JsonObject> ExecuteOptimizedMcpAsync(string name, JsonObject args, CancellationToken token)
    {
        if (!preferencesService.Preferences.McpOptimized || !subscriptionEntitlements.CanUseOptimizedMcpServices)
            throw new UnauthorizedAccessException("Optimized MCP requires an eligible plan.");

        switch (name)
        {
            case "get_app_context":
            case "get_current_file":
            case "file_access_status":
                return await McpContextAsync(name, token);
            case "list_groups":
                return ListMcpGroups();
            case "list_files":
                return await ListMcpFilesAsync(args, token);
            case "list_local_folders":
                return ListMcpLocalFolders();
            case "list_local_files":
                return await ListMcpLocalFilesAsync(args, token);
            case "list_libraries":
            case "list_library_items":
            case "query_library_item":
                return ReadMcpLibraries(name, args);
            case "create_file":
            case "create_local_file":
                if (!await TryFlushMcpCurrentDrawingAsync()) throw new IOException("Save the current drawing before creating another.");
                return await CreateMcpDrawingAsync(args, local: name == "create_local_file", token);
            case "open_file":
            case "open_local_file":
            {
                string path = name == "open_file" ? ResolveMcpFileId(RequiredAi(args, "file_id")) : ResolveMcpFileUrl(RequiredAi(args, "file_url"));
                return await OpenMcpDrawingAsync(path, "Opened the drawing.", token);
            }
            case "restore_file_history":
            {
                string fileId = RequiredAi(args, "file_id");
                string path = ResolveMcpFileId(fileId);
                if (!Guid.TryParse(RequiredAi(args, "checkpoint_id"), out Guid checkpointId))
                    throw new ArgumentException("Choose a valid checkpoint ID.");
                var restored = await RestoreAiCheckpointAsync(path, checkpointId, token, mcpFileId: fileId);
                JsonObject result = new() { ["restored"] = restored is not null };
                if (restored is null) return result;
                result["checkpointId"] = checkpointId.ToString();
                if (restored.CheckpointId is { } post) result["restoreCheckpointId"] = post.ToString();
                if (restored.Warning is { } warning) result["appCheckpointWarning"] = warning;
                return result;
            }
        }

        string current = currentDocumentPath ?? throw new InvalidOperationException("Open a drawing first.");
        string context = CurrentInsertContext ?? throw new InvalidOperationException("Wait for the canvas to finish loading.");
        bool write = name is "rename_file" or "set_canvas_preferences" or "replace_view" or
            "adjust_elements" or "insert_math" or "add_library_item_to_canvas" or "navigate_canvas";
        await EnsureMcpCanvasAsync(current, context, token, write);

        if (name == "read_view")
        {
            var snapshot = await AiSnapshotAsync(current, context, token);
            await EnsureMcpCanvasAsync(current, context, token);
            if (!(args["include_elements"]?.GetValue<bool>() ?? true)) snapshot.Remove("elements");
            if (!(args["include_app_state"]?.GetValue<bool>() ?? true)) snapshot.Remove("appState");
            if (!(args["include_files"]?.GetValue<bool>() ?? false)) snapshot.Remove("files");
            snapshot["metadata"] = new JsonObject { ["source"] = "ExcalidrawZ Optimized MCP", ["currentFile"] = McpFileInfo(current) };
            return snapshot;
        }
        if (name == "replace_view") return await ReplaceMcpViewAsync(current, context, args, token);
        if (name == "set_canvas_preferences") return await SetAutomationCanvasPreferencesAsync(current, context, args, mcp: true, token);
        if (name == "export") return await ExportMcpDrawingAsync(current, context, args, token);
        if (name == "rename_file")
        {
            string target = args["file_id"]?.GetValue<string>() is { } id ? ResolveMcpFileId(id) : current;
            await EnsureAiFileAllowedAsync(target, token);
            var drawing = CoverDocuments.FirstOrDefault(item => item.Path.Equals(target, StringComparison.OrdinalIgnoreCase))
                ?? throw new IOException("The drawing is unavailable.");
            string? renamed = await RenameDocumentAsync(drawing, RequiredAi(args, "new_name"), automation: true, token);
            return new() { ["renamed"] = renamed is not null, ["file"] = renamed is null ? null : McpFileInfo(renamed) };
        }
        if (name == "insert_math")
            return await ApplyAiOperationsAsync(current, context, new JsonArray(CreateMcpMathOperation(args)), mcp: true, token);
        if (name == "get_current_file_checkpoints") return await ListMcpCurrentCheckpointsAsync(current, context, args, token);
        JsonObject response = await ExecuteAiToolAsync(name, args, current, context, edits: true, files: false, mcp: true, token);
        if (!write) await EnsureMcpCanvasAsync(current, context, token);
        return response;
    }

    private async Task<JsonObject> ListMcpCurrentCheckpointsAsync(string path, string context, JsonObject args, CancellationToken token)
    {
        var file = McpFileInfo(path);
        string kind = file["kind"]!.GetValue<string>();
        if (kind is not ("libraryFile" or "localFile"))
            throw new InvalidOperationException("get_current_file_checkpoints requires an active library file or linked local file.");

        int limit = Math.Clamp(args["limit"]?.GetValue<int>() ?? 50, 1, 200);
        bool automatedOnly = args["ai_only"]?.GetValue<bool>() == true;
        var history = await fileHistoryStore.LoadAsync(path, token);
        await EnsureMcpCanvasAsync(path, context, token);
        JsonArray entries = [];
        foreach (var checkpoint in history.Where(item => !automatedOnly || item.Source != FileCheckpointSource.User).Take(limit))
        {
            JsonObject entry = new()
            {
                ["id"] = checkpoint.Id.ToString(), ["source"] = JsonNamingPolicy.SnakeCaseLower.ConvertName(checkpoint.Source.ToString()),
                ["updated_at"] = checkpoint.UpdatedAt.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
                ["content_size"] = checkpoint.ByteCount,
            };
            if (checkpoint.Description is { } description) entry["description"] = description;
            entries.Add(entry);
        }
        return new()
        {
            [kind == "libraryFile" ? "file_id" : "file_url"] = file[kind == "libraryFile" ? "id" : "file_url"]?.DeepClone(),
            ["file_kind"] = kind, ["file_name"] = file["name"]?.DeepClone(),
            ["history"] = entries, ["returned"] = entries.Count, ["limit"] = limit,
        };
    }

    private Task<JsonObject> ReplaceMcpViewAsync(string path, string context, JsonObject args, CancellationToken token)
    {
        string input = RequiredAi(args, "elements");
        string? updateId = args["client_update_id"]?.GetValue<string>();
        return mcpReplaceViewReplay.RunAsync(AutomationDrawingKey(path), updateId,
            cancellation => EnsureMcpCanvasAsync(path, context, cancellation, write: true),
            cancellation => ApplyMcpViewAsync(path, context, input, updateId, cancellation), token);
    }

    private async Task<JsonObject> ApplyMcpViewAsync(string path, string context, string input, string? updateId, CancellationToken token)
    {
        JsonObject files = [];
        var (elements, camera) = await McpViewInput.ResolveAsync(input, async (id, cancellation) =>
        {
            var checkpoint = await ReadMcpCheckpointAsync(path, id, cancellation);
            if (checkpoint?["files"] is JsonObject resources)
                foreach (var (fileId, resource) in resources) files[fileId] = resource?.DeepClone();
            return checkpoint?["elements"]?.AsArray();
        }, token);
        var referencedFiles = elements.Select(element => element?["fileId"]?.GetValue<string>()).OfType<string>().ToHashSet(StringComparer.Ordinal);
        foreach (string fileId in files.Select(item => item.Key).Where(key => !referencedFiles.Contains(key)).ToArray()) files.Remove(fileId);
        return await ApplyAiOperationsAsync(path, context,
            new JsonArray(new JsonObject { ["op"] = "add", ["elements"] = elements, ["files"] = files }),
            mcp: true, token, replace: true, camera: camera, clientUpdateId: updateId);
    }

    private async Task<bool> TryFlushMcpCurrentDrawingAsync() =>
        currentDocumentPath is null || await FlushCurrentDocumentAsync();

    private async Task<JsonObject> CreateMcpDrawingAsync(JsonObject args, bool local, CancellationToken token)
    {
        string? id = args[local ? "local_folder_id" : "group_id"]?.GetValue<string>();
        string target = local ? ResolveMcpLocalFolder(id ?? throw new ArgumentException("Missing local_folder_id."))
            : id is null ? defaultGroupPath : ResolveMcpGroup(id);
        string? name = args["name"]?.GetValue<string>();
        var created = await defaultLibraryDocuments.CreateNamedDocumentAsync(ExcalidrawDocument.CreateEmpty(), name, target, token);
        if (local) await RefreshLinkedDocumentFolderAsync(created.Path);
        else LoadDefaultLibraryDocuments();
        return await OpenMcpDrawingAsync(created.Path, "Created and opened the drawing.", token);
    }

    private async Task<JsonObject> OpenMcpDrawingAsync(string path, string message, CancellationToken token)
    {
        await EnsureAiFileAllowedAsync(path, token);
        token.ThrowIfCancellationRequested();
        await OpenDocumentAsync(path);
        if (!string.Equals(currentDocumentPath, path, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The requested drawing did not become active.");
        return new() { ["file"] = McpFileInfo(path), ["message"] = message };
    }

    private async Task<JsonObject?> ReadMcpCheckpointAsync(string path, string id, CancellationToken token)
    {
        if (!Guid.TryParse(id, out Guid checkpointId)) return null;
        var checkpoint = (await fileHistoryStore.LoadAsync(path, token)).FirstOrDefault(item => item.Id == checkpointId);
        if (checkpoint is null) return null;
        var document = await fileHistoryStore.ReadDocumentAsync(path, checkpoint, token);
        return JsonNode.Parse(document.ToJson())?.AsObject();
    }

    private async Task<JsonObject> McpContextAsync(string name, CancellationToken token)
    {
        string? path = currentDocumentPath;
        string? context = CurrentInsertContext;
        JsonObject file = McpFileInfo(path);
        bool readable = file["canReadContent"]?.GetValue<bool>() == true;
        if (name == "file_access_status")
            return new()
            {
                ["hasActiveFile"] = path is not null, ["canReadCurrentFile"] = readable,
                ["canUpdateView"] = file["canUpdateView"]?.DeepClone(), ["currentFile"] = file,
            };
        JsonObject canvas = new()
        {
            ["target"] = "normal", ["isReady"] = context is not null,
            ["loadedFileId"] = context is not null ? file["id"]?.DeepClone() : null,
            ["loadedFileMatchesCurrentFile"] = path is not null && context is not null,
        };
        if (name == "get_current_file") return new() { ["ready"] = !isDisposed, ["currentFile"] = file, ["canvas"] = canvas };
        canvas["preferences"] = null;
        if (readable && context is not null)
        {
            var reply = await canvasHost!.Client.RequestAsync(BridgeMessage.Create(BridgeEvents.RequestCanvasPreferences, new { }),
                BridgeEvents.CanvasPreferencesChanged, TimeSpan.FromSeconds(10), token);
            if (context != CurrentInsertContext || path != currentDocumentPath || !IsAutomationFileAllowed(path!))
                throw new InvalidOperationException("The active drawing or its access settings changed.");
            canvas["preferences"] = JsonNode.Parse(reply.GetProperty("preferences").GetRawText())?.AsObject();
        }
        return new()
        {
            ["serviceMode"] = "optimized", ["app"] = new JsonObject { ["name"] = "ExcalidrawZ", ["platform"] = "Windows" },
            ["ready"] = !isDisposed, ["currentFile"] = file, ["canvas"] = canvas,
        };
    }
}
