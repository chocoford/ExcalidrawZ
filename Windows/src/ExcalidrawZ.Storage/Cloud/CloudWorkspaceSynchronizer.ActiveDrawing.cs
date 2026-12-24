namespace ExcalidrawZ.Storage.Cloud;

public enum ActiveCloudDrawingChange { None, Downloaded, Conflict, RefreshFolder }

public sealed partial class CloudWorkspaceSynchronizer
{
    public async Task<ActiveCloudDrawingChange> CheckActiveDrawingAsync(string path, IProgress<CloudSyncProgress>? progress,
        CancellationToken token = default, Func<bool>? editorAllowsReplacement = null, Func<Task<bool>>? prepareReplacement = null)
    {
        string relative = CacheRelativePath(path, isFolder: false);
        var indexed = await ReadWorkspaceIndexAsync(token).ConfigureAwait(false);
        if (indexed is null || !indexed.Files.TryGetValue(relative, out var previous) || previous.Remote.Version is null ||
            !indexed.Folders.TryGetValue(Parent(relative), out string? parent)) return ActiveCloudDrawingChange.None;

        // The editor checks one drawing independently. Keep the workspace gate free until the candidate is ready to install.
        var remote = await provider.FindDrawingAsync(parent, previous.Remote, token).ConfigureAwait(false);
        if (remote is null) return ActiveCloudDrawingChange.RefreshFolder;
        if (remote.Version is null || remote.Version == previous.Remote.Version) return ActiveCloudDrawingChange.None;

        progress?.Report(new(CloudSyncPhase.Checking, relative));
        progress?.Report(new(CloudSyncPhase.Downloading, relative));
        byte[] content = await transfers.DownloadAsync(provider, remote, () => CloudDownloadSlots.Priority.Requested, token).ConfigureAwait(false);
        ValidateDrawing(content);
        await drawingCommitGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (editorAllowsReplacement?.Invoke() == false) return ActiveCloudDrawingChange.None;
            var latest = batchIndex ?? await ReadWorkspaceIndexAsync(token).ConfigureAwait(false);
            if (latest is null || latest.Files.GetValueOrDefault(relative) != previous || latest.Folders.GetValueOrDefault(Parent(relative)) != parent ||
                !File.Exists(path)) return ActiveCloudDrawingChange.None;
            if ((await ReadMovesAsync(token).ConfigureAwait(false)).Any(move => IsWithinMove(relative, move)) ||
                (await ReadDeletionsAsync(token).ConfigureAwait(false)).ContainsKey(remote.Id) ||
                (await OpenUploadJournalAsync(token).ConfigureAwait(false)).Pending.Any(upload =>
                    SamePath(upload.RelativePath, relative) || upload.ItemId == remote.Id) ||
                (await ReadConflictsAsync(token).ConfigureAwait(false)).Any(conflict => SamePath(relative, conflict.RelativePath)))
                return ActiveCloudDrawingChange.RefreshFolder;

            var candidate = new CloudSyncEntry(remote, Hash(content));
            var (_, conflictFound, changed, deferred) = await ApplyDownloadedDrawingAsync(relative, content, candidate,
                previous, previous.LocalHash, confirmedUpload: false, token,
                () => editorAllowsReplacement?.Invoke() == false, prepareReplacement).ConfigureAwait(false);
            if (deferred) return ActiveCloudDrawingChange.None;
            if (conflictFound) return ActiveCloudDrawingChange.Conflict;
            await SaveForegroundEntryAsync(latest, relative, parent, candidate).ConfigureAwait(false);
            return changed ? ActiveCloudDrawingChange.Downloaded : ActiveCloudDrawingChange.None;
        }
        finally { drawingCommitGate.Release(); }
    }

    public async Task<bool> DownloadRequestedDrawingAsync(string path, IProgress<CloudSyncProgress>? progress,
        CancellationToken token = default)
    {
        string relative = CacheRelativePath(path, isFolder: false);
        if (catalogDrawings?.GetValueOrDefault(relative) is not { } catalog) return File.Exists(path);
        if (File.Exists(path)) return true;
        progress?.Report(new(CloudSyncPhase.Downloading, relative));
        byte[] bytes = await transfers.DownloadAsync(provider, catalog.Item, () => CloudDownloadSlots.Priority.Requested, token).ConfigureAwait(false);
        ValidateDrawing(bytes);
        await drawingCommitGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (File.Exists(path)) return true;
            if (catalogDrawings?.GetValueOrDefault(relative) != catalog ||
                (await ReadMovesAsync(token).ConfigureAwait(false)).Any(move => IsWithinMove(relative, move)) ||
                (await ReadDeletionsAsync(token).ConfigureAwait(false)).ContainsKey(catalog.Item.Id) ||
                (await OpenUploadJournalAsync(token).ConfigureAwait(false)).Pending.Any(upload => SamePath(relative, upload.RelativePath)) ||
                (await ReadConflictsAsync(token).ConfigureAwait(false)).Any(conflict => SamePath(conflict.RelativePath, relative)))
                return false;
            var state = batchIndex ?? await ReadWorkspaceIndexAsync(token).ConfigureAwait(false) ??
                new(new(StringComparer.OrdinalIgnoreCase), new(StringComparer.OrdinalIgnoreCase) { [""] = rootId });
            var previous = state.Files.GetValueOrDefault(relative);
            if (previous is not null && previous.Remote.Id != catalog.Item.Id) return false;
            var entry = new CloudSyncEntry(catalog.Item, Hash(bytes));
            var (_, conflict, _, deferred) = await ApplyDownloadedDrawingAsync(relative, bytes, entry,
                previous, null, confirmedUpload: false, token).ConfigureAwait(false);
            if (conflict || deferred) return false;
            await SaveForegroundEntryAsync(state, relative, catalog.ParentId, entry).ConfigureAwait(false);
            return true;
        }
        finally { drawingCommitGate.Release(); }
    }

    private async Task SaveForegroundEntryAsync(CloudWorkspaceState state, string relative, string parent, CloudSyncEntry entry)
    {
        state.Files[relative] = entry;
        state.Folders[Parent(relative)] = parent;
        if (batchIndex is not null) foregroundCommits.Add(relative);
        await SaveWorkspaceIndexAsync(state.Files, state.Folders, CancellationToken.None).ConfigureAwait(false);
    }
}
