using System.Text.Json.Nodes;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Storage.Documents;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private string ResolveMcpFileId(string id)
    {
        if (ShowsMyFiles && Guid.TryParse(id, out Guid key) && libraryCatalog.IsInitialized &&
            libraryCatalog.Find(key) is { Kind: LibraryItemKind.File, State: LibraryItemState.Active } item)
            return ContainedStoragePath.Resolve(libraryRootPath, Path.GetRelativePath(libraryRootPath, item.Path));
        throw new ArgumentException("Choose an active drawing from list_files.");
    }

    private string ResolveMcpGroup(string id)
    {
        if (ShowsMyFiles && Guid.TryParse(id, out Guid key) && libraryCatalog.IsInitialized &&
            libraryCatalog.Find(key) is { Kind: LibraryItemKind.Group, State: LibraryItemState.Active, Role: not "root" } item)
            return ContainedStoragePath.Resolve(libraryRootPath, Path.GetRelativePath(libraryRootPath, item.Path));
        throw new ArgumentException("Choose a group from list_groups.");
    }

    private string ResolveMcpLocalFolder(string id)
    {
        string path = aiFileIds.GetValueOrDefault(id) ?? throw new ArgumentException("Choose a folder from list_local_folders.");
        path = ResolveMcpLinkedPath(path);
        if (!Directory.Exists(path)) throw new DirectoryNotFoundException("The linked folder is unavailable.");
        return path;
    }

    private string ResolveMcpFileUrl(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out Uri? uri) || !uri.IsFile || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            !uri.LocalPath.EndsWith(".excalidraw", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose a .excalidraw file URL from list_local_files.");
        return ResolveMcpLinkedPath(uri.LocalPath);
    }

    private string ResolveMcpLinkedPath(string path)
    {
        if (IsPathInside(path, CloudDataPath) || FindLinkedFolderRoot(path) is not { } root)
            throw new UnauthorizedAccessException("Only drawings in linked local folders can be opened through this tool.");
        return ContainedStoragePath.Resolve(root.Path, Path.GetRelativePath(root.Path, path));
    }

    private JsonObject McpFileInfo(string? path)
    {
        if (path is null) return new() { ["isOpen"] = false, ["canReadContent"] = false, ["canUpdateView"] = false };
        var entry = libraryCatalog.IsInitialized ? libraryCatalog.Find(path) : null;
        bool active = string.Equals(path, currentDocumentPath, StringComparison.OrdinalIgnoreCase);
        bool allowed = IsAutomationFileAllowed(path);
        bool unlocked = File.Exists(path) && !IsProtectedDrawing(path);
        var group = entry?.ParentId is { } parent ? libraryCatalog.Find(parent) : null;
        string kind = entry is not null ? "libraryFile" : IsPathInside(path, CloudDataPath) ? "cloudStorageFile" :
            FindLinkedFolderRoot(path) is not null ? "localFile" : "temporaryFile";
        JsonObject info = new()
        {
            ["id"] = entry?.Id.ToString() ?? AiFileId(path), ["name"] = entry?.Name ?? Path.GetFileNameWithoutExtension(path),
            ["isOpen"] = active, ["kind"] = kind, ["isInTrash"] = entry?.State == LibraryItemState.Deleted,
            ["allowsFileAccess"] = allowed, ["lockedContentAllowsRead"] = unlocked, ["canReadContent"] = allowed && unlocked,
            ["canUpdateView"] = active && CurrentInsertContext is not null && currentCollaborationRoom is null &&
                allowed && unlocked && aiRunning.IsCompleted,
        };
        if (group is not null)
        {
            info["group_id"] = group.Id.ToString();
            info["group"] = group.Name;
        }
        if (kind == "localFile")
        {
            info["file_url"] = new Uri(path).AbsoluteUri;
            info["path"] = path;
            info["local_folder_id"] = AiFileId(Path.GetDirectoryName(path)!);
        }
        return info;
    }

    private JsonObject ListMcpGroups()
    {
        if (!ShowsMyFiles) return new() { ["groups"] = new JsonArray(), ["returned"] = 0 };
        if (!libraryCatalog.IsInitialized) throw new InvalidOperationException("My Files is unavailable.");
        var items = libraryCatalog.AllItems();
        var childCounts = items.ToLookup(item => item.ParentId);
        JsonArray groups = new(items.Where(item => item.Kind == LibraryItemKind.Group && item.Role != "root").Select(item => (JsonNode)new JsonObject
        {
            ["id"] = item.Id.ToString(), ["name"] = item.Name, ["parent_id"] = item.ParentId?.ToString(),
            ["depth"] = item.RelativePath.Count(character => character is '/' or '\\'),
            ["file_count"] = childCounts[item.Id].Count(child => child.Kind == LibraryItemKind.File),
            ["children_count"] = childCounts[item.Id].Count(child => child.Kind == LibraryItemKind.Group),
            ["can_create_file"] = true, ["is_current"] = item.Path.Equals(activeGroupPath, StringComparison.OrdinalIgnoreCase),
        }).ToArray());
        return new() { ["groups"] = groups, ["returned"] = groups.Count };
    }

    private async Task<JsonObject> ListMcpFilesAsync(JsonObject args, CancellationToken token)
    {
        if (!ShowsMyFiles) return new() { ["files"] = new JsonArray(), ["returned"] = 0 };
        if (!libraryCatalog.IsInitialized) throw new InvalidOperationException("My Files is unavailable.");
        bool includeTrash = args["include_trashed"]?.GetValue<bool>() ?? false;
        int limit = Math.Clamp(args["limit"]?.GetValue<int>() ?? 100, 1, 200);
        var candidates = libraryCatalog.AllItems(includeTrash).Where(item => item.Kind == LibraryItemKind.File &&
            (item.State == LibraryItemState.Active || includeTrash && item.State == LibraryItemState.Deleted))
            .OrderByDescending(item => item.UpdatedAt).Take(limit).ToArray();
        JsonArray files = [];
        int omitted = 0;
        foreach (var item in candidates)
        {
            if (!await CanListMcpDrawingAsync(item.Path, token)) { omitted++; continue; }
            var group = item.ParentId is { } parent ? libraryCatalog.Find(parent) : null;
            files.Add(new JsonObject
            {
                ["id"] = item.Id.ToString(), ["name"] = item.Name, ["group_id"] = group?.Id.ToString(),
                ["group"] = group?.Name, ["updatedAt"] = item.UpdatedAt.ToString("O"), ["inTrash"] = item.State == LibraryItemState.Deleted,
            });
        }
        return new()
        {
            ["files"] = files, ["returned"] = files.Count, ["limit"] = limit, ["omitted_unreadable_files"] = omitted,
            ["unreadable_files_policy"] = "Drawings with AI access disabled or locked content are omitted.",
        };
    }

    private IEnumerable<string> McpLocalRoots() => linkedFolderNavigationItems.Keys
        .Where(path => !IsPathInside(path, CloudDataPath) && FindLinkedFolderRoot(path)?.Path == path && Directory.Exists(path));

    private JsonObject ListMcpLocalFolders()
    {
        JsonArray folders = new(linkedFolderNavigationItems.Keys.Where(path => !IsPathInside(path, CloudDataPath) && Directory.Exists(path))
            .Select(path => (JsonNode)new JsonObject
            {
                ["local_folder_id"] = AiFileId(path), ["name"] = Path.GetFileName(path), ["path"] = path,
                ["can_create_file"] = true, ["is_current"] = path.Equals(activeGroupPath, StringComparison.OrdinalIgnoreCase),
            }).ToArray());
        return new() { ["local_folders"] = folders, ["returned"] = folders.Count };
    }

    private async Task<JsonObject> ListMcpLocalFilesAsync(JsonObject args, CancellationToken token)
    {
        int limit = Math.Clamp(args["limit"]?.GetValue<int>() ?? 100, 1, 200);
        bool deep = args["deep"]?.GetValue<bool>() ?? true;
        IEnumerable<string> roots = args["local_folder_id"]?.GetValue<string>() is { Length: > 0 } id
            ? [ResolveMcpLocalFolder(id)] : McpLocalRoots();
        var options = new EnumerationOptions { RecurseSubdirectories = deep, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
        JsonArray files = [];
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        foreach (var (folder, path) in roots.SelectMany(folder => Directory.EnumerateFiles(folder, "*.excalidraw", options)
                     .Select(path => (folder, path))).Where(item => seen.Add(item.path)).Take(limit))
        {
            if (!await CanListMcpDrawingAsync(path, token)) continue;
            FileInfo info = new(path);
            if (!info.Exists) continue;
            files.Add(new JsonObject
            {
                ["file_url"] = new Uri(path).AbsoluteUri, ["path"] = path, ["name"] = info.Name,
                ["local_folder_id"] = AiFileId(folder), ["local_folder_path"] = folder,
                ["updated_at"] = info.LastWriteTimeUtc.ToString("O"), ["size_bytes"] = info.Length,
            });
        }
        return new() { ["files"] = files, ["returned"] = files.Count, ["limit"] = limit, ["deep"] = deep };
    }

    private async Task<bool> CanListMcpDrawingAsync(string path, CancellationToken token)
    {
        try
        {
            await EnsureAiFileAllowedAsync(path, token);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return false; }
    }
}
