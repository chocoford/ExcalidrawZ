using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ExcalidrawZ.App.ViewModels;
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
    private static readonly HashSet<string> AiCanvasPreferenceKeys = new(["viewBackgroundColor", "gridModeEnabled", "zenModeEnabled", "viewModeEnabled", "objectsSnapModeEnabled"], StringComparer.Ordinal);
    private static string RequiredAi(JsonObject arguments, string name) => arguments[name]?.GetValue<string>() is { Length: > 0 } value ? value : throw new ArgumentException("Missing " + name);
    private string AiFileId(string path)
    {
        path = Path.GetFullPath(path);
        string? existing = aiFileIds.FirstOrDefault(pair => pair.Value.Equals(path, StringComparison.OrdinalIgnoreCase)).Key;
        if (existing is not null) return existing;
        string id = Guid.NewGuid().ToString("N"); aiFileIds[id] = path; return id;
    }
    private string AutomationDrawingKey(string path) =>
        libraryCatalog.IsInitialized && libraryCatalog.Find(path) is { } item
            ? "library:" + item.Id.ToString("N")
            : Path.GetFullPath(path);

    private bool IsAutomationFileAllowed(string path) =>
        !preferencesService.Preferences.AutomationExcludedDrawings.Contains(AutomationDrawingKey(path));

    private void TransferAutomationFileAccess(string previousKey, string destination)
    {
        var exclusions = preferencesService.Preferences.AutomationExcludedDrawings;
        if (!exclusions.Remove(previousKey)) return;
        exclusions.Add(AutomationDrawingKey(destination));
        _ = preferencesService.SaveAsync();
    }

    private async Task EnsureAiFileAllowedAsync(string path, CancellationToken token)
    {
        if (!IsAutomationFileAllowed(path)) throw new UnauthorizedAccessException(AppText.Get("AIAndMCPAccessIs_fe5aaff"));
        if (documentStore.IsKnownProtected(path) || LockedContentEnvelope.IsLocked(await File.ReadAllBytesAsync(path, token)))
            throw new UnauthorizedAccessException(AppText.Get("AIAndMCPCannotAccess_12bf463"));
        if (!IsAutomationFileAllowed(path)) throw new UnauthorizedAccessException(AppText.Get("AIAndMCPAccessIs_fe5aaff"));
    }

    private void RelocateAutomationFileAccess(string source, string destination)
    {
        var exclusions = preferencesService.Preferences.AutomationExcludedDrawings;
        string[] moved = exclusions.Where(key => !key.StartsWith("library:", StringComparison.Ordinal) && IsPathInside(key, source)).ToArray();
        if (moved.Length == 0) return;
        foreach (string path in moved)
        {
            exclusions.Remove(path);
            string relative = Path.GetRelativePath(source, path);
            exclusions.Add(relative == "." ? destination : Path.Combine(destination, relative));
        }
        _ = preferencesService.SaveAsync();
    }

    private ToggleMenuFlyoutItem CreateAutomationFileAccessMenu(SidebarDocumentItem document)
    {
        ToggleMenuFlyoutItem item = new() { Text = AppText.Get("AllowAIAndMCPAccess_97e2196") };
        item.IsChecked = IsAutomationFileAllowed(document.Path);
        item.Click += async (_, _) =>
        {
            var exclusions = preferencesService.Preferences.AutomationExcludedDrawings;
            string key = AutomationDrawingKey(document.Path);
            if (item.IsChecked) exclusions.Remove(key);
            else exclusions.Add(key);
            await preferencesService.SaveAsync();
            RefreshRecentDocumentNavigationItems();
        };
        return item;
    }
    private string ResolveAiFile(JsonObject arguments, bool files, string? origin)
    {
        string? id = arguments["file_id"]?.GetValue<string>();
        string path = id is null ? origin ?? throw new InvalidOperationException(AppText.Get("OpenADrawingFirst_8418aa2")) : aiFileIds.GetValueOrDefault(id) ?? throw new ArgumentException("Unknown file identifier. List files first.");
        if (!path.Equals(origin, StringComparison.OrdinalIgnoreCase) && !libraryWorkspace.IsInLibrary(path) && FindLinkedFolderRoot(path) is null) throw new UnauthorizedAccessException(AppText.Get("ThisFolderIsNoLonger_328787f"));
        if (!files && !path.Equals(origin, StringComparison.OrdinalIgnoreCase)) throw new UnauthorizedAccessException(AppText.Get("FileAccessHasNotBeen_e04a9b6"));
        return path;
    }
    private void EnsureAiCanvasTarget(string path, string context, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (isDisposed || systemSessionLocked || currentPage != MainPage.Canvas ||
            !ViewModel.IsCanvasReady || pendingDocumentLoad is not null || activeFileOpenTransition is not null ||
            !string.Equals(path, currentDocumentPath, StringComparison.OrdinalIgnoreCase) || context != CurrentInsertContext ||
            !IsAutomationFileAllowed(path) || documentStore.IsKnownProtected(path))
            throw new InvalidOperationException(AppText.Get("TheDrawingOrItsAccess_6937222"));
    }

    private async Task<JsonObject> AiSnapshotAsync(string path, string context, CancellationToken token)
    {
        EnsureAiCanvasTarget(path, context, token);
        JsonElement reply = await RequestDrawingExportAsync(context, new { contextId = context, format = "snapshot" }, token);
        EnsureAiCanvasTarget(path, context, token);
        return JsonNode.Parse(reply.GetProperty("document").GetRawText())!.AsObject();
    }
    private async Task<JsonObject> ReadAiCanvasImageAsync(string path, string context, string scope, CancellationToken token)
    {
        await EnsureAiFileAllowedAsync(path, token);
        EnsureAiCanvasTarget(path, context, token);
        string data;
        if (scope == "viewport")
        {
            var host = canvasHost!;
            byte[] bytes = await host.CapturePreviewAsync() ?? throw new IOException(AppText.Get("TheCanvasImageIsNot_9aaef5a"));
            if (!ReferenceEquals(host, canvasHost)) throw new InvalidOperationException(AppText.Get("TheDrawingOrItsAccess_6937222"));
            data = "data:image/png;base64," + Convert.ToBase64String(bytes);
        }
        else if (scope == "full")
        {
            JsonObject scene = await AiSnapshotAsync(path, context, token);
            var reply = await RequestDrawingExportAsync(context, new { contextId = context, format = "png", document = scene, theme = GetEffectiveTheme(), withBackground = true, embedScene = false, scale = 1 }, token);
            data = reply.GetProperty("blobData").GetString() ?? throw new IOException(AppText.Get("TheCanvasImageIsNot_9aaef5a"));
            if (!data.StartsWith("data:", StringComparison.Ordinal)) data = "data:image/png;base64," + data;
        }
        else throw new ArgumentException("Choose viewport or full scope.");
        EnsureAiCanvasTarget(path, context, token);
        if (data.Length > 16 * 1024 * 1024) throw new IOException(AppText.Get("TheCanvasImageIsToo_b6e0099"));
        return new JsonObject { ["message"] = "Canvas image captured", ["files"] = new JsonArray(new JsonObject { ["type"] = "base64EncodedImage", ["data"] = data }) };
    }

    private async Task<JsonObject> ExecuteAiToolAsync(string name, JsonObject arguments, string? origin, string? context, bool edits, bool files, bool mcp, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (name == "datetime") return new() { ["datetime"] = DateTimeOffset.Now.ToString("O") };
        if (name == "calculator") return new() { ["result"] = ArithmeticExpression.Evaluate(RequiredAi(arguments, "expression")) };
        if (name == "web_search")
        {
            if (aiClient is null) throw new InvalidOperationException(AppText.Get("ConnectTheAIServiceFirst_8b427fd"));
            return new() { ["result"] = await aiClient.WebSearchAsync(RequiredAi(arguments, "query"), token) };
        }
        if (name == "web_fetch")
        {
            Uri uri = new(RequiredAi(arguments, "url"));
            if (!await ShowCloudFormAsync(AppText.Get("OpenWebsiteForAI_62a4b20"), new TextBlock { Text = uri.AbsoluteUri, TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap, IsTextSelectionEnabled = true, MaxWidth = 420 },
                AppText.Get("Allow_e213c16"), CanvasAiChatPanel.XamlRoot, token))
                throw new UnauthorizedAccessException(AppText.Get("WebsiteAccessWasDeclined_0ab2380"));
            return new() { ["url"] = uri.AbsoluteUri, ["text"] = await PublicWebReader.ReadAsync(uri, token) };
        }
        if (name == "file_access_status") return new() { ["currentFile"] = origin is not null, ["otherFiles"] = files, ["editCanvas"] = edits };
        if (context != CurrentInsertContext || !string.Equals(origin, currentDocumentPath, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException(AppText.Get("TheActiveDrawingChangedStart_12e6685"));
        if (name == "get_current_file") return origin is null ? new() { ["message"] = "No file is open" } : new() { ["id"] = AiFileId(origin), ["name"] = Path.GetFileNameWithoutExtension(origin) };
        if (name is "list_all_files" or "list_groups" or "list_local_folders" or "list_local_files")
        {
            if (!files) throw new UnauthorizedAccessException(AppText.Get("EnableFileAccessFirst_a239ed4"));
            JsonArray entries = [];
            IEnumerable<string> linkedRoots = linkedFolderNavigationItems.Values.Select(item => item.DataContext).OfType<SidebarLinkedFolderItem>().Select(folder => folder.Path).Distinct(StringComparer.OrdinalIgnoreCase);
            IEnumerable<string> roots = name == "list_groups" ? [libraryRootPath] : name == "list_all_files" ? linkedRoots.Prepend(libraryRootPath) : linkedRoots;
            if (arguments["folder_id"]?.GetValue<string>() is { } folderId)
            {
                string folder = aiFileIds.GetValueOrDefault(folderId) ?? throw new ArgumentException("Unknown folder identifier.");
                if (!Directory.Exists(folder) || !roots.Any(root => IsPathInside(folder, root))) throw new UnauthorizedAccessException(AppText.Get("TheFolderIsNoLonger_4f1fb3b"));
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
            string path = ResolveAiFile(arguments, files, origin);
            await EnsureAiFileAllowedAsync(path, token);
            JsonObject scene = path.Equals(origin, StringComparison.OrdinalIgnoreCase) && context is not null
                ? await AiSnapshotAsync(path, context, token)
                : JsonNode.Parse(Encoding.UTF8.GetString((await documentStore.ReadAsync(path, token)).Content))!.AsObject();
            token.ThrowIfCancellationRequested();
            if (!IsAutomationFileAllowed(path) || documentStore.IsKnownProtected(path))
                throw new UnauthorizedAccessException(AppText.Get("TheDrawingOrItsAccess_6937222"));
            if (!mcp) aiOrigins.Add(path);
            return AiFileReader.Read(scene, arguments);
        }
        if (name == "read_canvas_image")
        {
            if (origin is null || context is null) throw new InvalidOperationException(AppText.Get("OpenADrawingFirst_8418aa2"));
            var image = await ReadAiCanvasImageAsync(origin, context, arguments["scope"]?.GetValue<string>() ?? "viewport", token);
            EnsureAiCanvasTarget(origin, context, token);
            if (!mcp) aiOrigins.Add(origin);
            return image;
        }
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
        if (!edits) throw new UnauthorizedAccessException(AppText.Get("CanvasEditsHaveNotBeen_62c8171"));
        if (origin is null || context is null) throw new InvalidOperationException(AppText.Get("OpenADrawingFirst_8418aa2"));
        await EnsureAiFileAllowedAsync(origin, token);
        if (!mcp) aiOrigins.Add(origin);
        if (name == "export")
        { await ShowDrawingExportAsync(arguments["format"]?.GetValue<string>() == "pdf" ? DrawingExportRoute.Pdf : DrawingExportRoute.Home); return new() { ["message"] = "Export opened" }; }
        if (name == "rename_file")
        { var document = CoverDocuments.FirstOrDefault(item => item.Path.Equals(origin, StringComparison.OrdinalIgnoreCase)) ?? throw new IOException(AppText.Get("TheDrawingIsNotIn_080b382")); await RenameDocumentAsync(document, arguments["name"]?.GetValue<string>(), automation: true, token); return new() { ["message"] = "Rename dialog completed" }; }
        if (name == "restore_file_history")
        {
            var restored = await RestoreAiCheckpointAsync(origin, Guid.Parse(RequiredAi(arguments, "checkpoint_id")), token);
            return new() { ["message"] = restored is null ? "Restore canceled" : restored.Warning ?? "Checkpoint restored" };
        }
        if (name == "navigate_canvas")
        {
            var reply = await canvasHost!.Client.RequestAsync(BridgeMessage.Create(BridgeEvents.NavigateCanvas, new { contextId = context, arguments }), BridgeEvents.CanvasNavigated, TimeSpan.FromSeconds(10), token);
            return JsonNode.Parse(reply.GetRawText())!.AsObject();
        }
        if (name == "set_canvas_preferences")
        {
            var preferences = arguments["preferences"]?.AsObject() ?? throw new ArgumentException("Missing preferences.");
            if (preferences.Any(pair => !AiCanvasPreferenceKeys.Contains(pair.Key))) throw new ArgumentException("Unsupported canvas preference.");
            return await SetAutomationCanvasPreferencesAsync(origin, context, preferences, mcp, token);
        }
        JsonArray ops;
        if (name == "add_library_item_to_canvas")
        {
            var libraries = canvasLibraryStore.Load(); var collection = libraries.Single(item => item.Id.ToString() == RequiredAi(arguments, "library_id"));
            var item = collection.Document.Items.Single(item => item.Id == RequiredAi(arguments, "item_id"));
            JsonObject insert = new() { ["op"] = "add", ["elements"] = JsonNode.Parse(item.Elements.GetRawText()), ["regenerateIds"] = true,
                ["files"] = collection.Document.Root.TryGetProperty("files", out var fileData) ? JsonNode.Parse(fileData.GetRawText()) : null };
            if (arguments["x"] is { } x && arguments["y"] is { } y)
                insert["position"] = new JsonObject { ["x"] = x.DeepClone(), ["y"] = y.DeepClone() };
            ops = new(insert);
        }
        else ops = DrawingAiOperations(name, arguments);
        bool dryRun = name == "adjust_elements" && arguments["dryRun"]?.GetValue<bool>() == true;
        if (!dryRun && name == "adjust_elements" && arguments["approvalReason"]?.GetValue<string>() is { Length: > 0 } reason &&
            !await ShowCloudFormAsync(AppText.Get("ApplyDrawingChanges_5408d4b"), new TextBlock { Text = reason, TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap },
                AppText.Get("Apply_31e392d"), mcp ? null : CanvasAiChatPanel.XamlRoot, token))
            throw new UnauthorizedAccessException(AppText.Get("DrawingChangesWereDeclined_e9c973e"));
        return await ApplyAiOperationsAsync(origin, context, ops, mcp, token, dryRun);
    }

    private JsonArray DrawingAiOperations(string name, JsonObject arguments)
    {
        if (name == "insert_math")
            return new(arguments.ContainsKey("mode") ? CreateMcpMathOperation(arguments) : new JsonObject
            {
                ["op"] = "latex", ["latex"] = RequiredAi(arguments, "latex"), ["color"] = arguments["color"]?.DeepClone(),
            });
        if (name != "adjust_elements") throw new ArgumentException("Unknown tool: " + name);
        if (arguments["version"]?.GetValue<string>() is { } version && version != "1")
            throw new ArgumentException("This app supports drawing operation version 1.");
        return arguments["ops"] as JsonArray ?? throw new ArgumentException("Missing ops.");
    }

    private async Task<JsonObject> ApplyAiOperationsAsync(string path, string context, JsonArray ops, bool mcp,
        CancellationToken token, bool dryRun = false, bool replace = false, JsonObject? camera = null, string? clientUpdateId = null)
    {
        await documentTransitionGate.WaitAsync(token);
        try
        {
            if (mcp) await EnsureMcpCanvasAsync(path, context, token, write: true);
            else await EnsureAiFileAllowedAsync(path, token);
            EnsureAiCanvasTarget(path, context, token);
            if (dryRun)
            {
                var validated = await RequestOperationsAsync(path, context, ops, dryRun: true, replace, camera, token);
                validated["message"] = "Changes validated without editing the drawing.";
                return validated;
            }
            if (!await FlushCurrentDocumentAsync()) throw new IOException(AppText.Get("SaveTheDrawingBeforeApplying_60ab612"));
            JsonObject before = await AiSnapshotAsync(path, context, token);
            bool mcpReplacement = mcp && replace;
            string auditSuffix = mcpReplacement && !string.IsNullOrWhiteSpace(clientUpdateId) ? $" ({clientUpdateId})" : "";
            string beforeDescription = mcpReplacement ? "Before MCP update" + auditSuffix : mcp ? "Before MCP changes" : "Before AI changes";
            var checkpoint = await fileHistoryStore.RecordAsync(path, ExcalidrawDocument.Parse(before.ToJsonString()), mcp ? FileCheckpointSource.McpPre : FileCheckpointSource.AiPre, description: beforeDescription, token: token);
            // Finish a dispatched edit and save it even if the turn stops or the caller disconnects.
            token.ThrowIfCancellationRequested();
            CancellationToken commitToken = securityAccessCancellation.Token;
            var result = await RequestOperationsAsync(path, context, ops, dryRun: false, replace, camera, commitToken);
            if (!mcp && !aiTurnHasRevertCheckpoint)
            {
                aiRevertCheckpoint = checkpoint.Id;
                aiRevertPath = path;
                aiTurnHasRevertCheckpoint = true;
            }
            string afterDescription = mcpReplacement ? "MCP update" + auditSuffix : mcp ? "MCP changes" : "AI changes";
            try
            {
                JsonObject after = await AiSnapshotAsync(path, context, commitToken);
                var afterCheckpoint = await fileHistoryStore.RecordAsync(path, ExcalidrawDocument.Parse(after.ToJsonString()), mcp ? FileCheckpointSource.McpPost : FileCheckpointSource.AiPost, description: afterDescription, token: commitToken);
                result["appPostCheckpointId"] = afterCheckpoint.Id.ToString();
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            { result["appCheckpointWarning"] = $"The canvas was updated, but the resulting checkpoint could not be saved. {exception.Message}"; }
            bool saved = await FlushCurrentDocumentAsync();
            if (!saved)
            {
                string warning = AppText.Get("TheChangesAreOnThe_88e2364");
                result["appCheckpointWarning"] = result["appCheckpointWarning"] is { } previous ? $"{previous} {warning}" : warning;
            }
            QueueFileHistoryRefresh();
            result["message"] = saved ? "Canvas changes applied and the drawing was saved." : AppText.Get("TheChangesAreOnThe_88e2364");
            result["appFileHistoryCheckpointStatus"] = "recorded";
            result["appPreCheckpointId"] = checkpoint.Id.ToString();
            return result;
        }
        finally { documentTransitionGate.Release(); }
    }

    private async Task<JsonObject> RequestOperationsAsync(string path, string context, JsonArray ops,
        bool dryRun, bool replace, JsonObject? camera, CancellationToken token)
    {
        EnsureAiCanvasTarget(path, context, token);
        var reply = await canvasHost!.Client.RequestAsync(BridgeMessage.Create(BridgeEvents.ApplyOperations,
            new { contextId = context, ops, dryRun, replace, camera }), BridgeEvents.OperationsApplied, TimeSpan.FromSeconds(90), token);
        if (reply.TryGetProperty("error", out var error)) throw new IOException(error.GetString());
        EnsureAiCanvasTarget(path, context, token);
        return JsonNode.Parse(reply.GetRawText())!.AsObject();
    }
    private async Task RevertAiChangesAsync()
    {
        if (aiRevertCheckpoint is not { } id || aiRevertPath != currentDocumentPath || aiRevertPath is null) return;
        if (await RestoreAiCheckpointAsync(aiRevertPath, id, CancellationToken.None) is not null) aiRevertCheckpoint = null;
    }

    private sealed record AiCheckpointRestore(Guid? CheckpointId, string? Warning);
    private bool aiRestoreConfirmationOpen;

    private async Task<AiCheckpointRestore?> RestoreAiCheckpointAsync(string path, Guid id, CancellationToken token, string? mcpFileId = null)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token, securityAccessCancellation.Token);
        token = lifetime.Token;
        bool IsActive() => string.Equals(path, currentDocumentPath, StringComparison.OrdinalIgnoreCase);

        void CheckTarget()
        {
            token.ThrowIfCancellationRequested();
            if (isDisposed || systemSessionLocked) throw new OperationCanceledException(token);
            if (mcpFileId is not null)
            {
                if (!preferencesService.Preferences.McpEnabled || !preferencesService.Preferences.McpOptimized ||
                    !subscriptionEntitlements.CanUseOptimizedMcpServices)
                    throw new UnauthorizedAccessException("Optimized MCP requires an eligible plan.");
                if (!aiRunning.IsCompleted || currentCollaborationRoom is not null)
                    throw new InvalidOperationException("Wait for AI Chat to finish and use a regular drawing before editing through MCP.");
                if (!path.Equals(ResolveMcpFileId(mcpFileId), StringComparison.OrdinalIgnoreCase))
                    throw new IOException(AppText.Get("TheDrawingChangedOrCould_cd48941"));
            }
            else if (!IsActive()) throw new IOException(AppText.Get("TheDrawingChangedOrCould_cd48941"));
        }

        CheckTarget();
        await EnsureAiFileAllowedAsync(path, token);
        var checkpoint = (await fileHistoryStore.LoadAsync(path, token)).FirstOrDefault(item => item.Id == id)
            ?? throw new ArgumentException("This checkpoint does not belong to the selected drawing.");
        var restored = await fileHistoryStore.ReadDocumentAsync(path, checkpoint, token);
        string confirmedVersion = (await DocumentFileAccess.ReadAsync(path, token)).Version;
        StackPanel confirmation = new() { Spacing = 8 };
        confirmation.Children.Add(SettingsFormLayout.Text(Path.GetFileNameWithoutExtension(path)));
        confirmation.Children.Add(SettingsFormLayout.Text(AppText.Get("TheCurrentDrawingWillBe_b63c937")));
        CheckTarget();
        if (aiRestoreConfirmationOpen) throw new InvalidOperationException("A drawing restore is already awaiting confirmation.");
        aiRestoreConfirmationOpen = true;
        try
        {
            if (!await ShowCloudFormAsync(AppText.Get("RestoreDrawing_cd31e90"), confirmation, AppText.Get("Restore_a76e13b"), token: token)) return null;
        }
        finally { aiRestoreConfirmationOpen = false; }

        await documentTransitionGate.WaitAsync(token);
        try
        {
            CheckTarget();
            bool active = IsActive();
            if (active && (await DocumentFileAccess.ReadAsync(path, token)).Version != confirmedVersion)
                throw new IOException(AppText.Get("TheDrawingChangedOrCould_cd48941"));
            CheckTarget();
            if (active && (CurrentInsertContext is null || !await FlushCurrentDocumentAsync()))
                throw new IOException(AppText.Get("TheDrawingChangedOrCould_cd48941"));
            await documentSaveGate.WaitAsync(token);
            try
            {
                CheckTarget();
                await EnsureAiFileAllowedAsync(path, token);
                CheckTarget();
                if (IsActive() != active) throw new IOException(AppText.Get("TheDrawingChangedOrCould_cd48941"));
                string expectedVersion = active
                    ? currentDocumentDiskVersion ?? throw new IOException(AppText.Get("TheCurrentDrawingHasNo_69d2e60"))
                    : confirmedVersion;
                CheckTarget();
                FileHistoryRestorer restorer = new(fileHistoryStore, documentStore);
                try { await restorer.RestoreAsync(path, restored, expectedVersion, active ? ReloadAsync : null, token); }
                catch (FileHistoryRestoreException exception)
                {
                    if (!isDisposed && active && IsActive())
                    {
                        if (!exception.OriginalRestored)
                        {
                            ResetCurrentDocumentState();
                            ShowPage(MainPage.FileHome);
                        }
                        else
                        {
                            ResetFileHistorySession();
                            RefreshCanvasDrawingSettingsFromDocument();
                            RefreshDocumentAfterSave(path);
                        }
                    }
                    throw;
                }
                if (active)
                {
                    ResetFileHistorySession();
                    RefreshCanvasDrawingSettingsFromDocument();
                }
                RefreshDocumentAfterSave(path);

                try
                {
                    var post = await fileHistoryStore.RecordAsync(path, restored, FileCheckpointSource.RestorePost,
                        description: $"Restore ({id})");
                    if (active) QueueFileHistoryRefresh();
                    return new(post.Id, null);
                }
                catch (Exception exception)
                {
                    string warning = AppText.Format("DrawingRestoredItsRestoreCheckpoint_36e7321", exception.Message);
                    ViewModel.StatusText = warning;
                    return new(null, warning);
                }
            }
            finally { documentSaveGate.Release(); }
        }
        finally { documentTransitionGate.Release(); }

        async Task ReloadAsync(ExcalidrawDocument document, string version)
        {
            if (!IsActive()) return;
            await LoadDocumentIntoCanvasAsync(path, document);
            if (!IsActive()) return;
            activeCanvasSession.SetDocumentBaseline(document, version);
            ViewModel.IsDirty = false;
        }
    }
}
