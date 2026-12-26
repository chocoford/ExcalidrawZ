using System.Security.Cryptography;
using System.Text.Json;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Storage.Documents;

namespace ExcalidrawZ.Storage.Cloud;

public sealed record CloudSyncEntry(CloudItem Remote, string LocalHash);
public sealed record CloudWorkspaceState(Dictionary<string, CloudSyncEntry> Files, Dictionary<string, string> Folders);
public sealed record CloudSyncResult(int Downloaded, int Uploaded, int Removed, IReadOnlyList<string> Conflicts,
    bool FoldersChanged = false, bool HasBlockedMoves = false, IReadOnlyList<CloudCacheRelocation>? Relocations = null);
public sealed record CloudSyncOptions(Action<string>? CacheAdded = null, Func<string?>? PreferredFolder = null,
    Func<string?>? RequestedDrawing = null, Action<IReadOnlyDictionary<string, IReadOnlyList<DrawingBrowserEntry>>>? CatalogReady = null,
    Func<string, bool>? IsEditorDrawing = null, Func<IReadOnlyList<string>>? RecentDrawings = null);

/// <summary>Version-aware synchronization of a connected folder's editable drawing cache.</summary>
public sealed partial class CloudWorkspaceSynchronizer(ICloudStorageProvider provider, string rootId, string cacheRoot,
    string statePath, IAtomicDocumentStore writer, SemaphoreSlim? localWriteGate = null,
    SemaphoreSlim? localTransitionGate = null, Func<CloudCacheRelocation, Task>? cacheRelocated = null,
    CloudDownloadSlots? downloadSlots = null) : IDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly SemaphoreSlim drawingCommitGate = new(1, 1);
    private readonly CloudDownloadSlots transfers = downloadSlots ?? new();
    private TaskCompletionSource drawingPriorityChanged = new(TaskCreationOptions.RunContinuationsAsynchronously);
    // Only accessed under drawingCommitGate. Foreground commits update the same baseline as the bulk pass.
    private CloudWorkspaceState? batchIndex;
    private readonly HashSet<string> foregroundCommits = new(StringComparer.OrdinalIgnoreCase);
    private volatile IReadOnlyDictionary<string, CloudCatalogDrawing>? catalogDrawings;
    private sealed record CloudCatalogDrawing(CloudItem Item, string ParentId);

    public void Dispose() { gate.Dispose(); drawingCommitGate.Dispose(); }
    public string CacheRoot => Path.GetFullPath(cacheRoot);

    public void NotifyDrawingPriorityChanged()
    {
        Interlocked.Exchange(ref drawingPriorityChanged, new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();
        transfers.RefreshPriorities();
    }

    public Task<CloudSyncResult> SyncAsync(CancellationToken token = default) => SyncAsync(null, token);

    public Task<CloudSyncResult> SyncAsync(IProgress<CloudSyncProgress>? progress, CancellationToken token = default) =>
        SyncAsync(progress, null, token);

    public Task<CloudSyncResult> SyncAsync(IProgress<CloudSyncProgress>? progress, Action<string>? cacheItemAdded,
        CancellationToken token = default) => SyncAsync(progress, cacheItemAdded, null, token);

    public Task<CloudSyncResult> SyncAsync(IProgress<CloudSyncProgress>? progress, Action<string>? cacheItemAdded,
        Func<string?>? preferredFolder, CancellationToken token = default) => SyncWithOptionsAsync(new(cacheItemAdded, preferredFolder), progress, token);

    public async Task<CloudSyncResult> SyncWithOptionsAsync(CloudSyncOptions options, IProgress<CloudSyncProgress>? progress,
        CancellationToken token = default)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try { await drawingCommitGate.WaitAsync(token).ConfigureAwait(false); }
        catch { gate.Release(); throw; }
        Dictionary<string, CloudSyncEntry> state = [];
        Dictionary<string, string> previousFolders = [];
        Dictionary<string, string> folders = new(StringComparer.OrdinalIgnoreCase) { [""] = rootId };
        UploadJournal? uploadJournal = null;
        bool stateLoaded = false;
        bool remoteListComplete = false;
        HashSet<string> blockedMoves = new(StringComparer.OrdinalIgnoreCase);
        List<CloudCacheRelocation> relocations = [];
        int downloaded = 0, uploaded = 0, removed = 0; List<string> conflicts = [];
        string? activeRelativePath = null;
        try
        {
            progress?.Report(new(CloudSyncPhase.Checking));
            Directory.CreateDirectory(cacheRoot);
            if (await ReadWorkspaceIndexAsync(token).ConfigureAwait(false) is { } saved)
            {
                state = saved.Files;
                previousFolders = saved.Folders;
            }
            stateLoaded = true;
            await RecoverCacheRelocationAsync(state, previousFolders, relocations, token).ConfigureAwait(false);
            blockedMoves = await ReplayMovesAsync(state, previousFolders, progress, token).ConfigureAwait(false);
            batchIndex = new(state, previousFolders);
            Dictionary<string, CloudItem> remote = new(StringComparer.OrdinalIgnoreCase);
            await WhileWaitingForNetworkAsync(async () =>
            {
                await ReadRemoteTreeAsync(remote, folders, token).ConfigureAwait(false);
                return true;
            }).ConfigureAwait(false);
            remoteListComplete = true;
            if (provider.HasStableItemIds)
                await ReconcileRemoteRelocationsAsync(state, previousFolders, remote, folders, blockedMoves,
                    relocations, progress, token).ConfigureAwait(false);
            conflicts.AddRange((await ReadConflictsAsync(token).ConfigureAwait(false)).Select(item => item.RelativePath));
            var pendingConflictPaths = conflicts.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var deletions = await ReadDeletionsAsync(token).ConfigureAwait(false);
            var uploads = uploadJournal = await OpenUploadJournalAsync(token).ConfigureAwait(false);
            var remoteIds = remote.Values.ToLookup(item => item.Id, StringComparer.Ordinal);
            if (deletions.Count > 0)
            {
                var missingDeletions = deletions.Keys.Where(id => !remoteIds.Contains(id)).ToArray();
                foreach (string id in missingDeletions) deletions.Remove(id);
                if (missingDeletions.Length > 0) await SaveDeletionsAsync(deletions, token).ConfigureAwait(false);
            }
            // The caller publishes relocations together after reconciliation to keep its selection stable.
            var reportAddition = relocations.Count == 0 ? options.CacheAdded : null;
            foreach (string folder in folders.Keys.Where(path => path.Length > 0 && !IsBlocked(path, blockedMoves)))
            {
                string path = LocalPath(folder);
                if (Directory.Exists(path)) continue;
                Directory.CreateDirectory(path);
                reportAddition?.Invoke(path);
            }

            var visible = remote.Where(pair => !IsBlocked(pair.Key, blockedMoves) && !IsQueuedDeletion(pair.Key, pair.Value)).ToArray();
            catalogDrawings = visible.ToDictionary(pair => pair.Key,
                pair => new CloudCatalogDrawing(pair.Value, folders[Parent(pair.Key)]), StringComparer.OrdinalIgnoreCase);
            if (options.CatalogReady is { } catalogReady)
            {
                catalogReady(visible.Select(pair => new DrawingBrowserEntry(Path.GetFileNameWithoutExtension(pair.Key), LocalPath(pair.Key),
                    false, pair.Value.ModifiedAtUtc ?? DateTime.MinValue, IsCloudPlaceholder: true))
                    .GroupBy(entry => Path.GetDirectoryName(entry.Path)!, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(group => group.Key, group => (IReadOnlyList<DrawingBrowserEntry>)group.ToArray(), StringComparer.OrdinalIgnoreCase));
            }

            bool IsQueuedDeletion(string relative, CloudItem item) => remoteIds[item.Id].Count() == 1 &&
                deletions.TryGetValue(item.Id, out var deletion) && item.Version is not null && item.Version == deletion.Version &&
                (SamePath(deletion.RelativePath, relative) || provider.HasStableItemIds && state.GetValueOrDefault(relative)?.Remote.Id == item.Id) &&
                !File.Exists(LocalPath(relative));

            var startingFiles = new Dictionary<string, CloudSyncEntry>(state, StringComparer.OrdinalIgnoreCase);
            var skipDownloads = remote.Where(pair => IsBlocked(pair.Key, blockedMoves) || IsQueuedDeletion(pair.Key, pair.Value))
                .Select(pair => pair.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            bool IsEditorDrawing(string relative) => options.IsEditorDrawing?.Invoke(relative) == true;
            CloudDownloadSlots.Priority PriorityFor(string relative) =>
                options.RequestedDrawing?.Invoke() is { } requested && SamePath(requested, relative)
                    ? CloudDownloadSlots.Priority.Requested
                    : (options.PreferredFolder?.Invoke() is { } folder && SamePath(Parent(relative), folder)) ||
                        options.RecentDrawings?.Invoke().Contains(relative, StringComparer.OrdinalIgnoreCase) == true
                        ? CloudDownloadSlots.Priority.Visible : CloudDownloadSlots.Priority.Background;
            bool CanPrefetch(string relative, CloudItem item) => !skipDownloads.Contains(relative) &&
                !pendingConflictPaths.Contains(relative) && !IsEditorDrawing(relative) &&
                (!startingFiles.TryGetValue(relative, out var cached) || cached.Remote.Id != item.Id || item.Version is null ||
                    cached.Remote.Version != item.Version || !File.Exists(LocalPath(relative)));

            System.Runtime.ExceptionServices.ExceptionDispatchInfo? failedDownload = null;
            string? failedRelative = null;
            await using var workItems = DownloadAheadAsync(remote, options, CanPrefetch, PriorityFor, progress, token)
                .GetAsyncEnumerator(CancellationToken.None);
            while (await WhileWaitingForNetworkAsync(() => workItems.MoveNextAsync().AsTask()).ConfigureAwait(false))
            {
                var work = workItems.Current;
                var (relative, item) = work.Entry;
                if (IsBlocked(relative, blockedMoves) || pendingConflictPaths.Contains(relative) || foregroundCommits.Contains(relative)) continue;
                activeRelativePath = relative;
                int conflictCount = conflicts.Count;
                progress?.Report(new(CloudSyncPhase.Checking, relative));
                string path = LocalPath(relative); state.TryGetValue(relative, out CloudSyncEntry? previous);
                var attempt = uploads.Find(relative, item.Id, provider.HasStableItemIds && remoteIds[item.Id].Count() == 1);
                bool remoteChanged = previous?.Remote.Id != item.Id || item.Version is null || item.Version != previous?.Remote.Version;
                // The editor owns remote replacement. A normal upload or a pending acknowledgement can still run.
                if ((remoteChanged || work.Download is not null) && attempt is null && IsEditorDrawing(relative) && File.Exists(path)) continue;
                var cached = await ReadCachedDrawingAsync(path, token).ConfigureAwait(false);
                byte[]? local = cached?.Content;
                string? hash = cached?.Version.ToLowerInvariant();
                bool localChanged = previous is not null && hash != previous.LocalHash;
                if (remoteIds[item.Id].Count() == 1 && deletions.TryGetValue(item.Id, out var deletion) &&
                    (SamePath(deletion.RelativePath, relative) || provider.HasStableItemIds && previous?.Remote.Id == item.Id))
                {
                    if (local is null && item.Version is not null && item.Version == deletion.Version)
                    {
                        await ApplyExplicitDeletionAsync(relative, item).ConfigureAwait(false);
                        continue;
                    }
                    // Ageing out a stale deletion lets sync restore a newer cloud revision.
                    await ClearDeletionAsync(item.Id).ConfigureAwait(false);
                }
                if (remoteChanged || local is null || attempt is not null)
                {
                    if (work.Download is null) progress?.Report(new(CloudSyncPhase.Downloading, relative));
                    byte[] content;
                    try
                    {
                        content = await WhileWaitingForNetworkAsync(() => work.Download ??
                            transfers.DownloadAsync(provider, item, () => PriorityFor(relative), token)).ConfigureAwait(false);
                        ValidateDrawing(content);
                    }
                    catch (Exception error) when (error is (IOException and not CloudRateLimitedException) or InvalidDataException or
                        JsonException or ArgumentException or TimeoutException || error is HttpRequestException { StatusCode: not null })
                    {
                        failedDownload ??= System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error);
                        failedRelative ??= relative;
                        progress?.Report(new(CloudSyncPhase.Failed, relative, error.Message));
                        continue;
                    }
                    if (state.GetValueOrDefault(relative) != previous ||
                        (IsEditorDrawing(relative) && File.Exists(path) && attempt is null)) continue;
                    string remoteHash = Hash(content);
                    bool confirmedUpload = attempt?.Matches(item, folders[Parent(relative)], previous, remoteHash) == true;
                    var remoteEntry = new CloudSyncEntry(item, remoteHash);
                    if (confirmedUpload)
                    {
                        // A successful upload may outlive the network reply or the local index write.
                        // Use the submitted bytes as the baseline before comparing newer local edits.
                        state[relative] = remoteEntry;
                    }
                    var (editedLocal, conflict, wroteCache, deferred) = await ApplyDownloadedDrawingAsync(relative, content,
                        remoteEntry, previous, hash, confirmedUpload, token, () => IsEditorDrawing(relative)).ConfigureAwait(false);
                    if (deferred) continue;
                    uploads.Acknowledge(attempt?.RelativePath);
                    if (conflict)
                    {
                        conflicts.Add(relative);
                        progress?.Report(new(CloudSyncPhase.Conflict, relative));
                        continue;
                    }
                    state[relative] = remoteEntry;
                    if (wroteCache)
                    {
                        downloaded++;
                        if (cached is null) reportAddition?.Invoke(path);
                    }
                    if (editedLocal is not null)
                    {
                        if (confirmedUpload)
                            await SaveWorkspaceIndexAsync(state, previousFolders, token).ConfigureAwait(false);
                        if (await TryUploadDrawingAsync(relative, editedLocal, item).ConfigureAwait(false)) uploaded++;
                    }
                }
                else if (localChanged && local is not null)
                {
                    if (await TryUploadDrawingAsync(relative, local, item).ConfigureAwait(false)) uploaded++;
                }
                else state[relative] = new(item, hash ?? previous!.LocalHash);
                progress?.Report(new(conflicts.Count > conflictCount ? CloudSyncPhase.Conflict : CloudSyncPhase.Synced, relative));
            }
            if (failedDownload is not null)
            {
                activeRelativePath = failedRelative;
                failedDownload.Throw();
            }

            foreach (string relative in state.Keys.Except(remote.Keys, StringComparer.OrdinalIgnoreCase).ToArray())
            {
                if (IsBlocked(relative, blockedMoves) || pendingConflictPaths.Contains(relative) ||
                    IsEditorDrawing(relative) || foregroundCommits.Contains(relative)) continue;
                var missing = state[relative];
                if (!await WhileWaitingForNetworkAsync(() => provider.ConfirmMissingItemRemovedAsync(missing.Remote, token)).ConfigureAwait(false))
                    continue;
                if (state.GetValueOrDefault(relative) != missing || IsEditorDrawing(relative)) continue;
                activeRelativePath = relative;
                progress?.Report(new(CloudSyncPhase.Processing, relative));
                if (localWriteGate is not null) await localWriteGate.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    if (IsEditorDrawing(relative)) continue;
                    string path = LocalPath(relative);
                    if (await ReadCachedDrawingAsync(path, token).ConfigureAwait(false) is { } cached)
                    {
                        if (cached.Version.Equals(missing.LocalHash, StringComparison.OrdinalIgnoreCase)) { File.Delete(path); removed++; }
                        else
                        {
                            await RecordConflictAsync(relative, cached.Content, null, token).ConfigureAwait(false);
                            conflicts.Add(relative);
                            progress?.Report(new(CloudSyncPhase.Conflict, relative));
                            continue;
                        }
                    }
                    state.Remove(relative);
                }
                finally { localWriteGate?.Release(); }
                progress?.Report(new(CloudSyncPhase.Synced, relative));
            }

            foreach (string folder in previousFolders.Keys.Where(path => path.Length > 0 && !folders.ContainsKey(path)).OrderByDescending(path => path.Length))
            {
                if (IsBlocked(folder, blockedMoves)) continue;
                string path = LocalPath(folder);
                if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any()) Directory.Delete(path);
            }
            foreach (string directory in Directory.EnumerateDirectories(cacheRoot, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }).OrderBy(path => path.Length))
            {
                string relative = Path.GetRelativePath(cacheRoot, directory).Replace('\\', '/');
                if (folders.ContainsKey(relative) || IsBlocked(relative, blockedMoves)) continue;
                activeRelativePath = relative;
                progress?.Report(new(CloudSyncPhase.Processing, relative));
                InvalidateRemoteIndex();
                string parentId = folders[Parent(relative)];
                var created = await WhileWaitingForNetworkAsync(() =>
                    provider.CreateFolderAsync(parentId, Path.GetFileName(directory), token)).ConfigureAwait(false);
                folders[relative] = created.Id;
                progress?.Report(new(CloudSyncPhase.Synced, relative));
            }

            foreach (string file in Directory.EnumerateFiles(cacheRoot, "*.excalidraw", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
            {
                string relative = Path.GetRelativePath(cacheRoot, file).Replace('\\', '/');
                if (IsBlocked(relative, blockedMoves)) continue;
                if (remote.ContainsKey(relative) || state.ContainsKey(relative) || conflicts.Contains(relative, StringComparer.OrdinalIgnoreCase)) continue;
                activeRelativePath = relative;
                progress?.Report(new(CloudSyncPhase.Checking, relative));
                var cached = await ReadCachedDrawingAsync(file, token).ConfigureAwait(false);
                if (cached is null)
                {
                    progress?.Report(new(CloudSyncPhase.Synced, relative));
                    continue;
                }
                bool created = await TryUploadDrawingAsync(relative, cached.Content).ConfigureAwait(false);
                if (created) uploaded++;
                progress?.Report(new(created ? CloudSyncPhase.Synced : CloudSyncPhase.Conflict, relative));
            }
            bool foldersChanged = previousFolders.Count != folders.Count || folders.Any(pair => !previousFolders.TryGetValue(pair.Key, out string? previous) || previous != pair.Value);
            foreach (var attempt in uploads.Pending)
                if (!IsBlocked(attempt.RelativePath, blockedMoves) && !remote.ContainsKey(attempt.RelativePath) &&
                    (attempt.ItemId is null || !remoteIds.Contains(attempt.ItemId)) && !File.Exists(LocalPath(attempt.RelativePath)))
                    uploads.Acknowledge(attempt.RelativePath);
            return new(downloaded, uploaded, removed, conflicts, foldersChanged || relocations.Count > 0,
                blockedMoves.Count > 0, relocations);

            async Task ApplyExplicitDeletionAsync(string relative, CloudItem item)
            {
                if (localWriteGate is not null) await localWriteGate.WaitAsync(token).ConfigureAwait(false);
                bool stillAbsent;
                try { stillAbsent = !File.Exists(LocalPath(relative)); }
                finally { localWriteGate?.Release(); }
                if (stillAbsent)
                {
                    progress?.Report(new(CloudSyncPhase.Processing, relative));
                    InvalidateRemoteIndex();
                    await WhileWaitingForNetworkAsync(async () =>
                    {
                        await provider.DeleteAsync(item, token).ConfigureAwait(false);
                        return true;
                    }).ConfigureAwait(false);
                    state.Remove(relative);
                    removed++;
                    progress?.Report(new(CloudSyncPhase.Synced, relative));
                }
                await ClearDeletionAsync(item.Id).ConfigureAwait(false);
            }

            async Task ClearDeletionAsync(string id)
            {
                deletions.Remove(id);
                await SaveDeletionsAsync(deletions, CancellationToken.None).ConfigureAwait(false);
            }

            async Task<bool> TryUploadDrawingAsync(string relative, byte[] bytes, CloudItem? item = null)
            {
                try { ValidateDrawing(bytes); }
                catch (Exception error) when (error is JsonException or InvalidDataException or ArgumentException)
                {
                    await RecordConflictAsync(relative, bytes, remoteBytes: null, token).ConfigureAwait(false);
                    conflicts.Add(relative);
                    return false;
                }
                progress?.Report(new(CloudSyncPhase.Uploading, relative));
                string parent = folders[Parent(relative)];
                string hash = Hash(bytes);
                await uploads.RecordAttemptAsync(new(relative, parent, item?.Id, state.GetValueOrDefault(relative)?.LocalHash, hash), token)
                    .ConfigureAwait(false);
                try
                {
                    InvalidateRemoteIndex();
                    var updated = await WhileWaitingForNetworkAsync(() =>
                        provider.UploadAsync(parent, item?.Name ?? Path.GetFileName(relative), bytes, item, token)).ConfigureAwait(false);
                    state[relative] = new(updated, hash);
                    uploads.Acknowledge(relative);
                    return true;
                }
                catch (CloudConflictException)
                {
                    // The listing is already stale. Keep the local edit for conflict review.
                    await RecordConflictAsync(relative, bytes, remoteBytes: null, token).ConfigureAwait(false);
                    uploads.Acknowledge(relative);
                    conflicts.Add(relative);
                    return false;
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception exception)
        { progress?.Report(new(CloudSyncPhase.Failed, activeRelativePath, exception.Message)); throw; }
        finally
        {
            // Preserve successful transfers even if a subsequent request fails or the app cancels.
            try
            {
                if (stateLoaded)
                {
                    if (remoteListComplete)
                    {
                        foreach (string path in folders.Keys.Where(path => IsBlocked(path, blockedMoves)).ToArray())
                            folders.Remove(path);
                        foreach (var (path, id) in previousFolders.Where(pair => IsBlocked(pair.Key, blockedMoves)))
                            folders[path] = id;
                    }
                    await SaveWorkspaceIndexAsync(state, remoteListComplete ? folders : previousFolders, CancellationToken.None).ConfigureAwait(false);
                    if (uploadJournal is not null) await uploadJournal.RemoveAcknowledgedAsync().ConfigureAwait(false);
                }
            }
            finally
            {
                batchIndex = null;
                foregroundCommits.Clear();
                drawingCommitGate.Release();
                gate.Release();
            }
        }

        async Task<T> WhileWaitingForNetworkAsync<T>(Func<Task<T>> wait)
        {
            drawingCommitGate.Release();
            try { return await wait().ConfigureAwait(false); }
            finally { await drawingCommitGate.WaitAsync(CancellationToken.None).ConfigureAwait(false); }
        }
    }

    private async Task EnterLocalMutationAsync(CancellationToken token)
    {
        // The editor can hold the save gate while moving or deleting a file, so neither wait may block.
        const string busy = "Wait for the current cloud sync to finish, then try again.";
        if (!await gate.WaitAsync(0, token).ConfigureAwait(false)) throw new IOException(busy);
        try
        {
            if (!await drawingCommitGate.WaitAsync(0, token).ConfigureAwait(false)) throw new IOException(busy);
        }
        catch
        {
            gate.Release();
            throw;
        }
    }

    private sealed record DownloadWork(KeyValuePair<string, CloudItem> Entry, Task<byte[]>? Download, bool WasBackground);

    private async IAsyncEnumerable<DownloadWork> DownloadAheadAsync(Dictionary<string, CloudItem> remote, CloudSyncOptions options,
        Func<string, CloudItem, bool> shouldDownload, Func<string, CloudDownloadSlots.Priority> priority, IProgress<CloudSyncProgress>? progress,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
    {
        using var downloads = CancellationTokenSource.CreateLinkedTokenSource(token);
        var byFolder = remote.Keys.GroupBy(Parent, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => new Queue<string>(group), StringComparer.OrdinalIgnoreCase);
        using var cursor = remote.Keys.OrderBy(path => Parent(path).Length != 0).GetEnumerator();
        HashSet<string> dispatched = new(StringComparer.OrdinalIgnoreCase);
        List<DownloadWork> pending = [];
        try
        {
            while (true)
            {
                Task priorityChange = Volatile.Read(ref drawingPriorityChanged).Task;
                string? requested = options.RequestedDrawing?.Invoke();
                if (requested is not null) Stage(requested, background: false);
                if (options.PreferredFolder?.Invoke() is { } folder && byFolder.TryGetValue(folder, out var visible))
                    while (pending.Count < CloudDownloadSlots.MaximumConcurrentDownloads && visible.TryDequeue(out string? path))
                        Stage(path, background: false);
                if (options.RecentDrawings?.Invoke() is { } recents)
                    foreach (string path in recents)
                    {
                        if (pending.Count == CloudDownloadSlots.MaximumConcurrentDownloads) break;
                        Stage(path, background: false);
                    }
                int stagedBackground = pending.Count(work => work.WasBackground);
                while (pending.Count < CloudDownloadSlots.MaximumConcurrentDownloads && stagedBackground < 2 && cursor.MoveNext())
                {
                    if (Stage(cursor.Current, background: true)) stagedBackground++;
                }
                if (pending.Count == 0) break;
                var ready = pending.FirstOrDefault(work => work.Download is null || work.Download.IsCompleted);
                if (ready is null)
                {
                    var completed = await Task.WhenAny(pending.Select(work => (Task)work.Download!).Append(priorityChange))
                        .WaitAsync(token).ConfigureAwait(false);
                    if (completed == priorityChange) continue;
                    ready = pending.First(work => work.Download == completed);
                }
                // Keep the yielded task in the cleanup set until the consumer finishes applying it.
                yield return ready;
                pending.Remove(ready);
            }
        }
        finally
        {
            await downloads.CancelAsync().ConfigureAwait(false);
            try { await Task.WhenAll(pending.Select(work => work.Download).OfType<Task<byte[]>>()).ConfigureAwait(false); }
            catch (Exception) { /* The consumer reports its own failure. Discard other staged transfers. */ }
        }

        bool Stage(string path, bool background)
        {
            if (pending.Count == CloudDownloadSlots.MaximumConcurrentDownloads ||
                !remote.TryGetValue(path, out var item) || !dispatched.Add(path)) return false;
            KeyValuePair<string, CloudItem> entry = new(path, item);
            pending.Add(new(entry, shouldDownload(path, item) ? DownloadAsync(entry) : null, background));
            return true;
        }

        async Task<byte[]> DownloadAsync(KeyValuePair<string, CloudItem> entry)
        {
            progress?.Report(new(CloudSyncPhase.Downloading, entry.Key));
            return await transfers.DownloadAsync(provider, entry.Value, () => priority(entry.Key), downloads.Token).ConfigureAwait(false);
        }
    }

    private async Task<(byte[]? LocalEdit, bool Conflict, bool WroteCache, bool Deferred)> ApplyDownloadedDrawingAsync(
        string relative, byte[] content, CloudSyncEntry remote, CloudSyncEntry? previous,
        string? localHashBeforeDownload, bool confirmedUpload, CancellationToken token, Func<bool>? editorOwnsReplacement = null,
        Func<Task<bool>>? prepareReplacement = null)
    {
        if (localWriteGate is not null)
        {
            if (prepareReplacement is null) await localWriteGate.WaitAsync(token).ConfigureAwait(false);
            else if (!localWriteGate.Wait(0, token)) return (null, false, false, true);
        }
        try
        {
            // Re-read under the write gate to include edits made during the download.
            string path = LocalPath(relative);
            var current = await ReadCachedDrawingAsync(path, token).ConfigureAwait(false);
            string? currentHash = current?.Version.ToLowerInvariant();
            if (currentHash == remote.LocalHash) return (null, false, false, false);
            if (current is not null)
            {
                // Renaming a remote drawing can change its revision without changing its bytes.
                if (confirmedUpload || previous is not null && remote.Remote.Id == previous.Remote.Id && remote.LocalHash == previous.LocalHash)
                    return (current.Content, false, false, false);
                if (previous is null || localHashBeforeDownload != previous.LocalHash || currentHash != localHashBeforeDownload)
                {
                    await RecordConflictAsync(relative, current.Content, content, token).ConfigureAwait(false);
                    return (null, true, false, false);
                }
                if (editorOwnsReplacement?.Invoke() == true) return (null, false, false, true);
            }

            if (prepareReplacement is not null && !await prepareReplacement().ConfigureAwait(false))
                return (null, false, false, true);
            if (editorOwnsReplacement?.Invoke() == true) return (null, false, false, true);

            if (writer is AtomicFileDocumentStore)
            {
                try
                {
                    if (current is null) await AtomicFileDocumentStore.CreateNewAsync(path, content, token).ConfigureAwait(false);
                    else await AtomicFileDocumentStore.ReplaceExistingAsync(path, content, current.Version, token).ConfigureAwait(false);
                }
                catch (IOException error) when (error is DocumentFileConflictException or FileNotFoundException or DirectoryNotFoundException ||
                    current is null && (File.Exists(path) || Directory.Exists(path)))
                { return (null, false, false, true); }
            }
            else await writer.WriteAsync(path, content, token).ConfigureAwait(false);
            return (null, false, true, false);
        }
        finally { localWriteGate?.Release(); }
    }

    private static async Task<DocumentFileContent?> ReadCachedDrawingAsync(string path, CancellationToken token)
    {
        try { return await DocumentFileAccess.ReadAsync(path, token).ConfigureAwait(false); }
        catch (IOException error) when (error is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    private async Task<CloudWorkspaceState?> ReadWorkspaceIndexAsync(CancellationToken token)
    {
        const string damaged = "The cloud cache index is damaged.";
        var state = await ReadPublishedJsonAsync<CloudWorkspaceState>(statePath, damaged, token).ConfigureAwait(false);
        if (state is null) return null;
        if (state.Files is null || state.Folders is null) throw new InvalidDataException(damaged);
        return new(new(state.Files, StringComparer.OrdinalIgnoreCase), new(state.Folders, StringComparer.OrdinalIgnoreCase));
    }

    private static async Task<T?> ReadPublishedJsonAsync<T>(string path, string invalidMessage, CancellationToken token) where T : class
    {
        try
        {
            // Readers can keep the previous generation open while its replacement is published.
            using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096, useAsync: true));
            string json = await reader.ReadToEndAsync(token).ConfigureAwait(false);
            return JsonSerializer.Deserialize<T>(json) ?? throw new InvalidDataException(invalidMessage);
        }
        catch (IOException error) when (error is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    private async Task EnumerateRemoteAsync(string parent, string prefix, Dictionary<string, CloudItem> files, Dictionary<string, string> folders, CancellationToken token)
    {
        foreach (CloudItem item in await provider.ListAsync(parent, token).ConfigureAwait(false))
        {
            if (files.Count + folders.Count > 10000 || prefix.Count(character => character == '/') > 64) throw new IOException("The connected folder is too large or too deeply nested.");
            CloudResponse.Name(item.Name);
            string path = prefix + item.Name;
            if (item.IsFolder)
            {
                if (!folders.TryAdd(path, item.Id)) throw new IOException("This cloud folder has names that differ only by letter case.");
                await EnumerateRemoteAsync(item.Id, path + "/", files, folders, token).ConfigureAwait(false);
            }
            else if (item.Name.EndsWith(".excalidraw", StringComparison.OrdinalIgnoreCase) && !files.TryAdd(path, item))
                throw new IOException("This cloud folder has drawing names that differ only by letter case.");
        }
    }

    private string LocalPath(string relative)
    {
        return ContainedStoragePath.Resolve(cacheRoot, relative.Replace('/', Path.DirectorySeparatorChar));
    }

    private static void ValidateDrawing(byte[] bytes)
    {
        if (!LockedContentEnvelope.IsLocked(bytes))
        {
            _ = DrawingSceneImporter.Read(bytes, ".excalidraw");
            return;
        }
        if (LockedContentEnvelope.Inspect(bytes).ContentType != "file")
            throw new InvalidDataException("The encrypted content is not a drawing.");
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static string Parent(string relative) => relative.Contains('/') ? relative[..relative.LastIndexOf('/')] : "";
}
