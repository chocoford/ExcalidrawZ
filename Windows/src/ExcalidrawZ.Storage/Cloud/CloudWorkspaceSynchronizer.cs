using System.Security.Cryptography;
using System.Text.Json;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Storage.Documents;

namespace ExcalidrawZ.Storage.Cloud;

public sealed record CloudSyncEntry(CloudItem Remote, string LocalHash);
public sealed record CloudWorkspaceState(Dictionary<string, CloudSyncEntry> Files, Dictionary<string, string> Folders);
public sealed record CloudSyncResult(int Downloaded, int Uploaded, int Removed, IReadOnlyList<string> Conflicts,
    bool FoldersChanged = false, bool HasBlockedMoves = false);

/// <summary>Version-aware synchronization of a connected folder's editable drawing cache.</summary>
public sealed partial class CloudWorkspaceSynchronizer(ICloudStorageProvider provider, string rootId, string cacheRoot, string statePath, IAtomicDocumentStore writer, SemaphoreSlim? localWriteGate = null) : IDisposable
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
        bool stateLoaded = false;
        bool remoteListComplete = false;
        int downloaded = 0, uploaded = 0, removed = 0; List<string> conflicts = [];
        string? activeRelativePath = null;
        try
        {
            progress?.Report(new(CloudSyncPhase.Checking));
            Directory.CreateDirectory(cacheRoot);
            if (File.Exists(statePath))
            {
                var saved = JsonSerializer.Deserialize<CloudWorkspaceState>(await File.ReadAllTextAsync(statePath, token).ConfigureAwait(false))
                    ?? throw new InvalidDataException("The cloud cache index is damaged.");
                state = new(saved.Files, StringComparer.OrdinalIgnoreCase); previousFolders = new(saved.Folders, StringComparer.OrdinalIgnoreCase);
            }
            stateLoaded = true;
            var blockedMoves = await ReplayMovesAsync(state, previousFolders, progress, token).ConfigureAwait(false);
            var pendingConflicts = await ReadConflictsAsync(token).ConfigureAwait(false);
            conflicts.AddRange(pendingConflicts.Select(item => item.RelativePath));
            var pendingConflictPaths = conflicts.ToHashSet(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, CloudItem> remote = new(StringComparer.OrdinalIgnoreCase);
            await EnumerateRemoteAsync(rootId, "", remote, folders, token).ConfigureAwait(false);
            remoteListComplete = true;
            HashSet<string> locallyRemovedFolders = previousFolders.Keys.Where(path => path.Length > 0 && !Directory.Exists(LocalPath(path))).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (string folder in folders.Keys.Where(path => path.Length > 0 && !locallyRemovedFolders.Contains(path))) Directory.CreateDirectory(LocalPath(folder));

            foreach ((string relative, CloudItem item) in remote)
            {
                if (blockedMoves.Contains(relative) || pendingConflictPaths.Contains(relative)) continue;
                activeRelativePath = relative;
                int conflictCount = conflicts.Count;
                progress?.Report(new(CloudSyncPhase.Checking, relative));
                string path = LocalPath(relative); state.TryGetValue(relative, out CloudSyncEntry? previous);
                byte[]? local = File.Exists(path) ? await File.ReadAllBytesAsync(path, token).ConfigureAwait(false) : null;
                string? hash = local is null ? null : Hash(local);
                bool localChanged = previous is not null && hash != previous.LocalHash;
                bool remoteChanged = previous is null || item.Version is null || item.Version != previous.Remote.Version;
                if (local is null && previous is not null && !remoteChanged)
                {
                    progress?.Report(new(CloudSyncPhase.Processing, relative));
                    await provider.DeleteAsync(item, token).ConfigureAwait(false); state.Remove(relative); removed++;
                    progress?.Report(new(CloudSyncPhase.Synced, relative)); continue;
                }
                if (remoteChanged)
                {
                    progress?.Report(new(CloudSyncPhase.Downloading, relative));
                    byte[] content = await provider.DownloadAsync(item, token).ConfigureAwait(false);
                    if (LockedContentEnvelope.IsLocked(content)) _ = LockedContentEnvelope.Inspect(content);
                    else _ = DrawingSceneImporter.Read(content, ".excalidraw");
                    string remoteHash = Hash(content);
                    if (localWriteGate is not null) await localWriteGate.WaitAsync(token).ConfigureAwait(false);
                    try
                    {
                        // An editor can save while the download is in flight. Preserve that edit as well.
                        byte[]? current = File.Exists(path) ? await File.ReadAllBytesAsync(path, token).ConfigureAwait(false) : null;
                        string? currentHash = current is null ? null : Hash(current);
                        if (current is not null && currentHash != remoteHash && (localChanged || previous is null || currentHash != hash))
                        {
                            await RecordConflictAsync(relative, current, content, token).ConfigureAwait(false);
                            conflicts.Add(relative);
                            progress?.Report(new(CloudSyncPhase.Conflict, relative));
                            continue;
                        }
                        await writer.WriteAsync(path, content, token).ConfigureAwait(false);
                        state[relative] = new(item, remoteHash);
                        downloaded++;
                    }
                    finally { localWriteGate?.Release(); }
                }
                else if (localChanged && local is not null)
                {
                    progress?.Report(new(CloudSyncPhase.Uploading, relative));
                    try
                    {
                        var updated = await provider.UploadAsync(folders[Parent(relative)], item.Name, local, item, token).ConfigureAwait(false);
                        state[relative] = new(updated, hash!);
                        uploaded++;
                    }
                    catch (CloudConflictException)
                    {
                        // The provider rejected the revision after the listing. Keep the local edit
                        // and let the review fetch the current remote version of this drawing.
                        await RecordConflictAsync(relative, local, remoteBytes: null, token).ConfigureAwait(false);
                        conflicts.Add(relative);
                    }
                }
                else state[relative] = new(item, hash ?? previous!.LocalHash);
                progress?.Report(new(conflicts.Count > conflictCount ? CloudSyncPhase.Conflict : CloudSyncPhase.Synced, relative));
            }

            foreach (string relative in state.Keys.Except(remote.Keys, StringComparer.OrdinalIgnoreCase).ToArray())
            {
                if (blockedMoves.Contains(relative) || pendingConflictPaths.Contains(relative)) continue;
                if (!await provider.ConfirmMissingItemRemovedAsync(state[relative].Remote, token).ConfigureAwait(false))
                    continue;
                activeRelativePath = relative;
                progress?.Report(new(CloudSyncPhase.Processing, relative));
                if (localWriteGate is not null) await localWriteGate.WaitAsync(token).ConfigureAwait(false);
                try
                {
                string path = LocalPath(relative);
                if (File.Exists(path))
                {
                    byte[] local = await File.ReadAllBytesAsync(path, token).ConfigureAwait(false);
                    if (Hash(local) == state[relative].LocalHash) { File.Delete(path); removed++; }
                    else
                    {
                        await RecordConflictAsync(relative, local, null, token).ConfigureAwait(false);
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
                string path = LocalPath(folder);
                if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any()) Directory.Delete(path);
            }
            foreach (string folder in locallyRemovedFolders.OrderByDescending(path => path.Length))
            {
                // A drive.file listing cannot tell whether an apparently empty folder has ungranted files.
                if (provider is GoogleDriveProvider) continue;
                if (!folders.TryGetValue(folder, out string? id)) continue;
                // Re-check contents, including non-drawing files, before deleting a folder.
                if ((await provider.ListAsync(id, token).ConfigureAwait(false)).Count != 0) continue;
                activeRelativePath = folder;
                progress?.Report(new(CloudSyncPhase.Processing, folder));
                await provider.DeleteAsync(new(id, Path.GetFileName(folder), true, null), token).ConfigureAwait(false);
                folders.Remove(folder);
                string path = LocalPath(folder); if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any()) Directory.Delete(path);
                progress?.Report(new(CloudSyncPhase.Synced, folder));
            }
            foreach (string directory in Directory.EnumerateDirectories(cacheRoot, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }).OrderBy(path => path.Length))
            {
                string relative = Path.GetRelativePath(cacheRoot, directory).Replace('\\', '/');
                if (folders.ContainsKey(relative)) continue;
                activeRelativePath = relative;
                progress?.Report(new(CloudSyncPhase.Processing, relative));
                var created = await provider.CreateFolderAsync(folders[Parent(relative)], Path.GetFileName(directory), token).ConfigureAwait(false);
                folders[relative] = created.Id;
                progress?.Report(new(CloudSyncPhase.Synced, relative));
            }

            foreach (string file in Directory.EnumerateFiles(cacheRoot, "*.excalidraw", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
            {
                string relative = Path.GetRelativePath(cacheRoot, file).Replace('\\', '/');
                if (blockedMoves.Contains(relative)) continue;
                if (remote.ContainsKey(relative) || state.ContainsKey(relative) || conflicts.Contains(relative, StringComparer.OrdinalIgnoreCase)) continue;
                activeRelativePath = relative;
                progress?.Report(new(CloudSyncPhase.Checking, relative));
                byte[] bytes = await File.ReadAllBytesAsync(file, token).ConfigureAwait(false);
                if (LockedContentEnvelope.IsLocked(bytes)) _ = LockedContentEnvelope.Inspect(bytes);
                else _ = DrawingSceneImporter.Read(bytes, ".excalidraw");
                progress?.Report(new(CloudSyncPhase.Uploading, relative));
                CloudItem created = await provider.UploadAsync(folders[Parent(relative)], Path.GetFileName(file), bytes, token: token).ConfigureAwait(false);
                state[relative] = new(created, Hash(bytes)); uploaded++;
                progress?.Report(new(CloudSyncPhase.Synced, relative));
            }
            bool foldersChanged = previousFolders.Count != folders.Count || folders.Any(pair => !previousFolders.TryGetValue(pair.Key, out string? previous) || previous != pair.Value);
            return new(downloaded, uploaded, removed, conflicts, foldersChanged, blockedMoves.Count > 0);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception exception)
        { progress?.Report(new(CloudSyncPhase.Failed, activeRelativePath, exception.Message)); throw; }
        finally
        {
            // Preserve successful transfers even if a subsequent request fails or the app cancels.
            try { if (stateLoaded) await writer.WriteAsync(statePath, JsonSerializer.SerializeToUtf8Bytes(new CloudWorkspaceState(state, remoteListComplete ? folders : previousFolders)), CancellationToken.None).ConfigureAwait(false); }
            finally { gate.Release(); }
        }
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
    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static string Parent(string relative) => relative.Contains('/') ? relative[..relative.LastIndexOf('/')] : "";
}
