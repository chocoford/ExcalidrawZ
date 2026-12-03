using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ExcalidrawZ.App.Views;
using ExcalidrawZ.Canvas.Bridge;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Storage.AI;
using ExcalidrawZ.Storage.Documents;
using Microsoft.UI.Xaml.Controls;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private readonly Dictionary<string, string> aiFileIds = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim automationGate = new(1, 1);
    private static readonly HashSet<string> AiCanvasPreferenceKeys = new(["viewBackgroundColor", "gridModeEnabled", "zenModeEnabled", "viewModeEnabled", "objectsSnapModeEnabled"], StringComparer.Ordinal);
    private static string RequiredAi(JsonObject arguments, string name) => arguments[name]?.GetValue<string>() is { Length: > 0 } value ? value : throw new ArgumentException("Missing " + name);
    private string AiFileId(string path)
    {
        path = Path.GetFullPath(path);
        string? existing = aiFileIds.FirstOrDefault(pair => pair.Value.Equals(path, StringComparison.OrdinalIgnoreCase)).Key;
        if (existing is not null) return existing;
        string id = Guid.NewGuid().ToString("N"); aiFileIds[id] = path; return id;
    }
    private static async Task EnsureAiFileAllowedAsync(string path, CancellationToken token)
    {
        if (LockedContentEnvelope.IsLocked(await File.ReadAllBytesAsync(path, token))) throw new UnauthorizedAccessException("AI and MCP cannot access locked drawings, including temporarily unlocked drawings.");
    }
    private string ResolveAiFile(JsonObject arguments, bool files, string? origin)
    {
        string? id = arguments["file_id"]?.GetValue<string>();
        string path = id is null ? origin ?? throw new InvalidOperationException("Open a drawing first.") : aiFileIds.GetValueOrDefault(id) ?? throw new ArgumentException("Unknown file identifier. List files first.");
        if (!path.Equals(origin, StringComparison.OrdinalIgnoreCase) && !libraryWorkspace.IsInLibrary(path) && FindLinkedFolderRoot(path) is null) throw new UnauthorizedAccessException("This folder is no longer linked.");
        if (!files && !path.Equals(origin, StringComparison.OrdinalIgnoreCase)) throw new UnauthorizedAccessException("File access has not been enabled for this conversation.");
        return path;
    }
    private async Task<JsonObject> AiSnapshotAsync(CancellationToken token)
    {
        string context = CurrentInsertContext ?? throw new InvalidOperationException("Open a drawing first.");
        JsonElement reply = await RequestDrawingExportAsync(context, new { contextId = context, format = "snapshot" }, token);
        return JsonNode.Parse(reply.GetProperty("document").GetRawText())!.AsObject();
    }
    private async Task<JsonObject> ReadAiCanvasImageAsync(string scope, CancellationToken token)
    {
        if (currentDocumentPath is not { } path) throw new InvalidOperationException("Open a drawing first.");
        await EnsureAiFileAllowedAsync(path, token); aiOrigins.Add(path);
        string data;
        if (scope == "viewport")
        {
            byte[] bytes = await canvasHost!.CapturePreviewAsync() ?? throw new IOException("The canvas image is not ready.");
            token.ThrowIfCancellationRequested(); data = "data:image/png;base64," + Convert.ToBase64String(bytes);
        }
        else if (scope == "full")
        {
            JsonObject scene = await AiSnapshotAsync(token); string context = CurrentInsertContext!;
            var reply = await RequestDrawingExportAsync(context, new { contextId = context, format = "png", document = scene, theme = GetEffectiveTheme(), withBackground = true, embedScene = false, scale = 1 }, token);
            data = reply.GetProperty("blobData").GetString() ?? throw new IOException("The canvas image is not ready.");
            if (!data.StartsWith("data:", StringComparison.Ordinal)) data = "data:image/png;base64," + data;
        }
        else throw new ArgumentException("Choose viewport or full scope.");
        if (data.Length > 16 * 1024 * 1024) throw new IOException("The canvas image is too large. Zoom to a smaller area.");
        return new JsonObject { ["message"] = "Canvas image captured", ["files"] = new JsonArray(new JsonObject { ["type"] = "base64EncodedImage", ["data"] = data }) };
    }

    private async Task<JsonObject> ExecuteAiToolAsync(string name, JsonObject arguments, string? origin, string? context, bool edits, bool files, bool mcp, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (name == "datetime") return new() { ["datetime"] = DateTimeOffset.Now.ToString("O") };
        if (name == "calculator") return new() { ["result"] = ArithmeticExpression.Evaluate(RequiredAi(arguments, "expression")) };
        if (name == "web_search")
        {
            if (aiClient is null) throw new InvalidOperationException("Connect the AI service first.");
            return new() { ["result"] = await aiClient.WebSearchAsync(RequiredAi(arguments, "query"), token) };
        }
        if (name == "web_fetch")
        {
            Uri uri = new(RequiredAi(arguments, "url"));
            if (!await ShowCloudFormAsync("Open website for AI?", new TextBlock { Text = uri.AbsoluteUri, TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap, IsTextSelectionEnabled = true, MaxWidth = 420 }, "Allow")) throw new UnauthorizedAccessException("Website access was declined.");
            return new() { ["url"] = uri.AbsoluteUri, ["text"] = await PublicWebReader.ReadAsync(uri, token) };
        }
        if (name == "file_access_status") return new() { ["currentFile"] = origin is not null, ["otherFiles"] = files, ["editCanvas"] = edits };
        if (context != CurrentInsertContext || !string.Equals(origin, currentDocumentPath, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("The active drawing changed. Start a new turn on this drawing.");
        if (name == "get_current_file") return origin is null ? new() { ["message"] = "No file is open" } : new() { ["id"] = AiFileId(origin), ["name"] = Path.GetFileNameWithoutExtension(origin) };
        if (name is "list_all_files" or "list_groups" or "list_local_folders" or "list_local_files")
        {
            if (!files) throw new UnauthorizedAccessException("Enable file access first.");
            JsonArray entries = [];
            IEnumerable<string> linkedRoots = linkedFolderNavigationItems.Values.Select(item => item.DataContext).OfType<SidebarLinkedFolderItem>().Select(folder => folder.Path).Distinct(StringComparer.OrdinalIgnoreCase);
            IEnumerable<string> roots = name == "list_groups" ? [libraryRootPath] : name == "list_all_files" ? linkedRoots.Prepend(libraryRootPath) : linkedRoots;
            if (arguments["folder_id"]?.GetValue<string>() is { } folderId)
            {
                string folder = aiFileIds.GetValueOrDefault(folderId) ?? throw new ArgumentException("Unknown folder identifier.");
                if (!Directory.Exists(folder) || !roots.Any(root => IsPathInside(folder, root))) throw new UnauthorizedAccessException("The folder is no longer available.");
                roots = [folder];
            }
            foreach (string root in roots)
            {
                if (!Directory.Exists(root)) continue;
                var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
                IEnumerable<string> paths = name is "list_groups" or "list_local_folders" ? Directory.EnumerateDirectories(root, "*", options).Prepend(root) : Directory.EnumerateFiles(root, "*.excalidraw", options);
                foreach (string path in paths.Take(2000)) entries.Add(new JsonObject { ["id"] = AiFileId(path), ["name"] = Path.GetRelativePath(root, path) == "." ? Path.GetFileName(root) : Path.GetRelativePath(root, path) });
            }
            return new() { ["items"] = entries };
        }
        if (name == "read_file")
        {
            string path = ResolveAiFile(arguments, files, origin); await EnsureAiFileAllowedAsync(path, token); aiOrigins.Add(path);
            JsonObject scene = path.Equals(origin, StringComparison.OrdinalIgnoreCase) ? await AiSnapshotAsync(token) : JsonNode.Parse(Encoding.UTF8.GetString((await documentStore.ReadAsync(path, token)).Content))!.AsObject();
            return AiFileReader.Read(scene, arguments);
        }
        if (name == "read_canvas_image") return await ReadAiCanvasImageAsync(arguments["scope"]?.GetValue<string>() ?? "viewport", token);
        if (name is "list_libraries" or "list_library_items" or "query_library_item")
        {
            var libraries = canvasLibraryStore.Load();
            if (name == "list_libraries") return new() { ["libraries"] = new JsonArray(libraries.Select(item => (JsonNode)new JsonObject { ["id"] = item.Id.ToString(), ["name"] = item.Name, ["count"] = item.Document.Items.Count }).ToArray()) };
            var collection = libraries.Single(item => item.Id.ToString() == RequiredAi(arguments, "library_id"));
            if (name == "query_library_item") return JsonNode.Parse(collection.Document.Items.Single(item => item.Id == RequiredAi(arguments, "item_id")).Root.GetRawText())!.AsObject();
            return new() { ["items"] = new JsonArray(collection.Document.Items.Select(item => (JsonNode)new JsonObject { ["id"] = item.Id, ["name"] = item.Name }).ToArray()) };
        }
        if (name == "query_file_history")
        {
            string path = ResolveAiFile(arguments, files, origin); await EnsureAiFileAllowedAsync(path, token);
            var history = await fileHistoryStore.LoadAsync(path, token);
            if (arguments["ai_only"]?.GetValue<bool>() == true) history = history.Where(item => item.Source is FileCheckpointSource.AiPre or FileCheckpointSource.AiPost).ToArray();
            return new() { ["checkpoints"] = JsonSerializer.SerializeToNode(history.Take(Math.Clamp(arguments["limit"]?.GetValue<int>() ?? 20, 1, 100))) };
        }
        if (!edits) throw new UnauthorizedAccessException("Canvas edits have not been enabled for this conversation.");
        if (origin is null || context is null) throw new InvalidOperationException("Open a drawing first.");
        await EnsureAiFileAllowedAsync(origin, token); aiOrigins.Add(origin);
        if (name == "export")
        { await ShowDrawingExportAsync(arguments["format"]?.GetValue<string>() == "pdf" ? DrawingExportRoute.Pdf : DrawingExportRoute.Home); return new() { ["message"] = "Export opened" }; }
        if (name == "rename_file")
        { var document = CoverDocuments.FirstOrDefault(item => item.Path.Equals(origin, StringComparison.OrdinalIgnoreCase)) ?? throw new IOException("The drawing is not in the library."); await RenameDocumentAsync(document, arguments["name"]?.GetValue<string>(), token); return new() { ["message"] = "Rename dialog completed" }; }
        if (name == "restore_file_history")
        { await RestoreAiCheckpointAsync(origin, Guid.Parse(RequiredAi(arguments, "checkpoint_id")), token); return new() { ["message"] = "Checkpoint restored" }; }
        if (name == "navigate_canvas")
        {
            var reply = await canvasHost!.Client.RequestAsync(BridgeMessage.Create(BridgeEvents.NavigateCanvas, new { contextId = context, arguments }), BridgeEvents.CanvasNavigated, TimeSpan.FromSeconds(10), token);
            return JsonNode.Parse(reply.GetRawText())!.AsObject();
        }
        if (name == "set_canvas_preferences")
        {
            var preferences = arguments["preferences"]?.AsObject() ?? throw new ArgumentException("Missing preferences.");
            if (preferences.Any(pair => !AiCanvasPreferenceKeys.Contains(pair.Key))) throw new ArgumentException("Unsupported canvas preference.");
            canvasHost!.Send(BridgeMessage.Create(BridgeEvents.SetCanvasPreferences, new { preferences }));
            return new() { ["message"] = "Canvas preferences updated" };
        }
        JsonArray ops;
        if (name == "adjust_elements") ops = arguments["ops"]?.AsArray() ?? throw new ArgumentException("Missing ops.");
        else if (name == "insert_math") ops = new(new JsonObject { ["op"] = "latex", ["latex"] = RequiredAi(arguments, "latex"), ["color"] = arguments["color"]?.DeepClone() });
        else if (name == "add_library_item_to_canvas")
        {
            var libraries = canvasLibraryStore.Load(); var collection = libraries.Single(item => item.Id.ToString() == RequiredAi(arguments, "library_id"));
            var item = collection.Document.Items.Single(item => item.Id == RequiredAi(arguments, "item_id"));
            ops = new(new JsonObject { ["op"] = "add", ["elements"] = JsonNode.Parse(item.Elements.GetRawText()), ["regenerateIds"] = true,
                ["files"] = collection.Document.Root.TryGetProperty("files", out var fileData) ? JsonNode.Parse(fileData.GetRawText()) : null });
        }
        else throw new ArgumentException("Unknown tool: " + name);
        await ApplyAiOperationsAsync(origin, context, ops, mcp, token); return new() { ["message"] = "Canvas changes applied. A recovery checkpoint was saved." };
    }

    private async Task ApplyAiOperationsAsync(string path, string context, JsonArray ops, bool mcp, CancellationToken token)
    {
        await automationGate.WaitAsync(token);
        try
        {
            if (context != CurrentInsertContext || path != currentDocumentPath) throw new InvalidOperationException("The drawing changed.");
            if (!await FlushCurrentDocumentAsync("automationPre")) throw new IOException("Save the drawing before applying changes.");
            JsonObject before = await AiSnapshotAsync(token);
            var checkpoint = await fileHistoryStore.RecordAsync(path, ExcalidrawDocument.Parse(before.ToJsonString()), mcp ? FileCheckpointSource.McpPre : FileCheckpointSource.AiPre, description: mcp ? "Before MCP changes" : "Before AI changes", token: token);
            if (!mcp) { aiRevertCheckpoint = checkpoint.Id; aiRevertPath = path; }
            var reply = await canvasHost!.Client.RequestAsync(BridgeMessage.Create(BridgeEvents.ApplyOperations, new { contextId = context, ops }), BridgeEvents.OperationsApplied, TimeSpan.FromSeconds(90), token);
            if (reply.TryGetProperty("error", out var error)) throw new IOException(error.GetString());
            JsonObject after = await AiSnapshotAsync(token);
            await fileHistoryStore.RecordAsync(path, ExcalidrawDocument.Parse(after.ToJsonString()), mcp ? FileCheckpointSource.McpPost : FileCheckpointSource.AiPost, description: mcp ? "MCP changes" : "AI changes", token: token);
            if (!await FlushCurrentDocumentAsync("automationPost")) throw new IOException("The changes are on the canvas. Saving needs another attempt.");
            QueueFileHistoryRefresh();
        }
        finally { automationGate.Release(); }
    }
    private async Task RevertAiChangesAsync()
    {
        if (!aiRunning.IsCompleted || aiRevertCheckpoint is not { } id || aiRevertPath != currentDocumentPath || aiRevertPath is null) return;
        await RestoreAiCheckpointAsync(aiRevertPath, id, CancellationToken.None); aiRevertCheckpoint = null;
    }
    private async Task RestoreAiCheckpointAsync(string path, Guid id, CancellationToken token)
    {
        if (!await ShowCloudFormAsync("Restore drawing?", new TextBlock { Text = "The current drawing will be kept in file history before restoring this checkpoint.", TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap }, "Restore")) return;
        if (path != currentDocumentPath || !await FlushCurrentDocumentAsync("aiRestore")) throw new IOException("The drawing changed or could not be saved.");
        var checkpoint = (await fileHistoryStore.LoadAsync(path, token)).Single(item => item.Id == id);
        var restored = await fileHistoryStore.ReadDocumentAsync(path, checkpoint, token);
        await documentSaveGate.WaitAsync(token);
        try
        {
            await new FileHistoryRestorer(fileHistoryStore, documentStore).RestoreAsync(path, restored, currentDocumentDiskVersion!, async (document, version) =>
            { await LoadDocumentIntoCanvasAsync(path, document); currentDocumentBase = document; currentDocumentDiskVersion = version; ViewModel.IsDirty = false; }, token);
            ResetFileHistorySession(); RefreshDocumentAfterSave(path);
        }
        finally { documentSaveGate.Release(); }
    }
}
