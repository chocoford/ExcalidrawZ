using System.Security.Cryptography;
using System.Text.Json;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Storage.Documents;

namespace ExcalidrawZ.Storage.Cloud;

public sealed record CloudSyncEntry(CloudItem Remote, string LocalHash);
public sealed record CloudWorkspaceState(Dictionary<string, CloudSyncEntry> Files, Dictionary<string, string> Folders);
public sealed record CloudSyncResult(int Downloaded, int Uploaded, int Removed, IReadOnlyList<string> Conflicts,
    bool FoldersChanged = false, bool HasBlockedMoves = false, IReadOnlyList<CloudCacheRelocation>? Relocations = null);

/// <summary>Version-aware synchronization of a connected folder's editable drawing cache.</summary>
public sealed partial class CloudWorkspaceSynchronizer(ICloudStorageProvider provider, string rootId, string cacheRoot,
    string statePath, IAtomicDocumentStore writer, SemaphoreSlim? localWriteGate = null,
    SemaphoreSlim? localTransitionGate = null, Func<CloudCacheRelocation, Task>? cacheRelocated = null) : IDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);
    public void Dispose() => gate.Dispose();
    public string CacheRoot => Path.GetFullPath(cacheRoot);

    public Task<CloudSyncResult> SyncAsync(CancellationToken token = default) => SyncAsync(null, token);

    public async Task<CloudSyncResult> SyncAsync(IProgress<CloudSyncProgress>? progress, CancellationToken token = default)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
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
            Dictionary<string, CloudItem> remote = new(StringComparer.OrdinalIgnoreCase);
            await EnumerateRemoteAsync(rootId, "", remote, folders, token).ConfigureAwait(false);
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
            foreach (string folder in folders.Keys.Where(path => path.Length > 0 && !IsBlocked(path, blockedMoves)))
                Directory.CreateDirectory(LocalPath(folder));

            foreach ((string relative, CloudItem item) in remote)
            {
                if (IsBlocked(relative, blockedMoves) || pendingConflictPaths.Contains(relative)) continue;
                activeRelativePath = relative;
                int conflictCount = conflicts.Count;
                progress?.Report(new(CloudSyncPhase.Checking, relative));
                string path = LocalPath(relative); state.TryGetValue(relative, out CloudSyncEntry? previous);
                var attempt = uploads.Find(relative, item.Id, provider.HasStableItemIds && remoteIds[item.Id].Count() == 1);
                var cached = await ReadCachedDrawingAsync(path, token).ConfigureAwait(false);
                byte[]? local = cached?.Content;
                string? hash = cached?.Version.ToLowerInvariant();
                bool localChanged = previous is not null && hash != previous.LocalHash;
                bool sameRemoteItem = previous?.Remote.Id == item.Id;
                bool remoteChanged = !sameRemoteItem || item.Version is null || item.Version != previous?.Remote.Version;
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
                    progress?.Report(new(CloudSyncPhase.Downloading, relative));
                    byte[] content = await provider.DownloadAsync(item, token).ConfigureAwait(false);
                    ValidateDrawing(content);
                    string remoteHash = Hash(content);
                    bool confirmedUpload = attempt?.Matches(item, folders[Parent(relative)], previous, remoteHash) == true;
                    var remoteEntry = new CloudSyncEntry(item, remoteHash);
                    if (confirmedUpload)
                    {
                        // A successful upload may outlive the network reply or the local index write.
                        // Use the submitted bytes as the baseline before comparing newer local edits.
                        state[relative] = remoteEntry;
                    }
                    var (editedLocal, conflict, wroteCache) = await ApplyDownloadedDrawingAsync(relative, content,
                        remoteEntry, previous, hash, confirmedUpload, token).ConfigureAwait(false);
                    uploads.Acknowledge(attempt?.RelativePath);
                    if (conflict)
                    {
                        conflicts.Add(relative);
                        progress?.Report(new(CloudSyncPhase.Conflict, relative));
                        continue;
                    }
                    state[relative] = remoteEntry;
                    if (wroteCache) downloaded++;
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

            foreach (string relative in state.Keys.Except(remote.Keys, StringComparer.OrdinalIgnoreCase).ToArray())
            {
                if (IsBlocked(relative, blockedMoves) || pendingConflictPaths.Contains(relative)) continue;
                if (!await provider.ConfirmMissingItemRemovedAsync(state[relative].Remote, token).ConfigureAwait(false))
                    continue;
                activeRelativePath = relative;
                progress?.Report(new(CloudSyncPhase.Processing, relative));
                if (localWriteGate is not null) await localWriteGate.WaitAsync(token).ConfigureAwait(false);
                try
                {
                string path = LocalPath(relative);
                if (await ReadCachedDrawingAsync(path, token).ConfigureAwait(false) is { } cached)
                {
                    if (cached.Version.Equals(state[relative].LocalHash, StringComparison.OrdinalIgnoreCase)) { File.Delete(path); removed++; }
                    else
                    {
                        await RecordConflictAsync(relative, cached.Content, null, token).ConfigureAwait(false);
                        conflicts.Add(relative); progress?.Report(new(CloudSyncPhase.Conflict, relative)); continue;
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
                var created = await provider.CreateFolderAsync(folders[Parent(relative)], Path.GetFileName(directory), token).ConfigureAwait(false);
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
                try
                {
                    if (!File.Exists(LocalPath(relative)))
                    {
                        progress?.Report(new(CloudSyncPhase.Processing, relative));
                        await provider.DeleteAsync(item, token).ConfigureAwait(false);
                        state.Remove(relative);
                        removed++;
                        progress?.Report(new(CloudSyncPhase.Synced, relative));
                    }
                    await ClearDeletionAsync(item.Id).ConfigureAwait(false);
                }
                finally { localWriteGate?.Release(); }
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
                    var updated = await provider.UploadAsync(parent, item?.Name ?? Path.GetFileName(relative), bytes, item, token).ConfigureAwait(false);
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
            finally { gate.Release(); }
        }
    }

    private async Task<(byte[]? LocalEdit, bool Conflict, bool WroteCache)> ApplyDownloadedDrawingAsync(
        string relative, byte[] content, CloudSyncEntry remote, CloudSyncEntry? previous,
        string? localHashBeforeDownload, bool confirmedUpload, CancellationToken token)
    {
        if (localWriteGate is not null) await localWriteGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            // Re-read under the write gate to include edits made during the download.
            string path = LocalPath(relative);
            var current = await ReadCachedDrawingAsync(path, token).ConfigureAwait(false);
            string? currentHash = current?.Version.ToLowerInvariant();
            if (currentHash == remote.LocalHash) return (null, false, false);
            if (current is not null)
            {
                // Renaming a remote drawing can change its revision without changing its bytes.
                if (confirmedUpload || previous is not null && remote.Remote.Id == previous.Remote.Id && remote.LocalHash == previous.LocalHash)
                    return (current.Content, false, false);
                if (previous is null || localHashBeforeDownload != previous.LocalHash || currentHash != localHashBeforeDownload)
                {
                    await RecordConflictAsync(relative, current.Content, content, token).ConfigureAwait(false);
                    return (null, true, false);
                }
            }

            await writer.WriteAsync(path, content, token).ConfigureAwait(false);
            return (null, false, true);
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
