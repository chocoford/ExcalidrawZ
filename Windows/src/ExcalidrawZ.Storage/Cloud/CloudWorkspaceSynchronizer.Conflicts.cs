using System.Text.Json;
using ExcalidrawZ.Storage.Documents;

namespace ExcalidrawZ.Storage.Cloud;

public sealed record CloudPendingConflict(Guid Id, string RelativePath, DateTimeOffset DetectedAt);
public sealed record CloudConflictSnapshot(CloudPendingConflict Conflict, byte[]? Local, byte[]? Remote, CloudItem? RemoteItem,
    string? LocalHash, string? RemoteHash);
public enum CloudConflictChoice { Local, Remote }

public sealed partial class CloudWorkspaceSynchronizer
{
    private string ConflictIndex => statePath + ".conflicts.json";
    private string ConflictSnapshotPath(Guid id, string version) => ContainedStoragePath.Resolve(statePath + ".conflicts", Path.Combine(id.ToString("N"), version + ".excalidraw"));

    private async Task<List<CloudPendingConflict>> ReadConflictsAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var records = await ReadPublishedJsonAsync<List<CloudPendingConflict>>(ConflictIndex,
            "The cloud conflict index is damaged.", token).ConfigureAwait(false) ?? [];
        foreach (var record in records) { if (record.Id == Guid.Empty) throw new InvalidDataException("Invalid cloud conflict identity."); _ = LocalPath(record.RelativePath); }
        if (records.Select(item => item.RelativePath).Distinct(StringComparer.OrdinalIgnoreCase).Count() != records.Count) throw new InvalidDataException("Duplicate cloud conflicts.");
        return records;
    }

    // Navigation only needs the last committed local index, even while sync is waiting on the provider.
    public async Task<IReadOnlyList<CloudPendingConflict>> ListConflictsAsync(CancellationToken token = default) =>
        await ReadConflictsAsync(token).ConfigureAwait(false);
    private async Task RecordConflictAsync(string relative, byte[] local, byte[]? remoteBytes, CancellationToken token)
    {
        var records = await ReadConflictsAsync(token).ConfigureAwait(false);
        var record = records.FirstOrDefault(item => item.RelativePath.Equals(relative, StringComparison.OrdinalIgnoreCase)) ?? new(Guid.NewGuid(), relative, DateTimeOffset.UtcNow);
        await writer.WriteAsync(ConflictSnapshotPath(record.Id, "local"), local, token).ConfigureAwait(false);
        if (remoteBytes is not null) await writer.WriteAsync(ConflictSnapshotPath(record.Id, "remote"), remoteBytes, token).ConfigureAwait(false);
        if (!records.Contains(record)) records.Add(record);
        await writer.WriteAsync(ConflictIndex, JsonSerializer.SerializeToUtf8Bytes(records), token).ConfigureAwait(false);
    }
    public async Task<CloudConflictSnapshot> PrepareConflictAsync(Guid id, CancellationToken token = default)
    {
        var conflict = (await ReadConflictsAsync(token).ConfigureAwait(false)).SingleOrDefault(item => item.Id == id) ?? throw new IOException("This conflict has already been resolved.");
        Dictionary<string, string> folders = new(StringComparer.OrdinalIgnoreCase) { [""] = rootId };
        var item = await FindRemoteConflictItemAsync(conflict.RelativePath, folders, token).ConfigureAwait(false);
        var state = await ReadWorkspaceIndexAsync(token).ConfigureAwait(false);
        await CheckConflictIdentityAsync(conflict.RelativePath, item, state, token).ConfigureAwait(false);
        string path = LocalPath(conflict.RelativePath);
        var local = await ReadCachedDrawingAsync(path, token).ConfigureAwait(false);
        byte[]? theirs = item is null ? null : await provider.DownloadAsync(item, token).ConfigureAwait(false);
        return new(conflict, local?.Content, theirs, item, local?.Version.ToLowerInvariant(), theirs is null ? null : Hash(theirs));
    }

    private async Task CheckConflictIdentityAsync(string relative, CloudItem? candidate, CloudWorkspaceState? state, CancellationToken token)
    {
        if (state?.Files.GetValueOrDefault(relative)?.Remote is not { } previous || candidate?.Id == previous.Id) return;
        if (candidate is null && !await provider.ConfirmMissingItemRemovedAsync(previous, token).ConfigureAwait(false))
            throw new CloudConflictException();
        if (!provider.HasStableItemIds) return;

        Dictionary<string, CloudItem> files = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string> folders = new(StringComparer.OrdinalIgnoreCase) { [""] = rootId };
        await EnumerateRemoteAsync(rootId, "", files, folders, token).ConfigureAwait(false);
        // Let normal sync rebase the conflict before offering actions on the old path.
        if (files.Values.Any(item => item.Id == previous.Id)) throw new CloudConflictException();
    }

    private async Task<CloudItem?> FindRemoteConflictItemAsync(string relative, Dictionary<string, string> folders, CancellationToken token)
    {
        string parentId = rootId;
        string parentPath = "";
        foreach (string segment in Parent(relative).Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var children = await provider.ListAsync(parentId, token).ConfigureAwait(false);
            var folder = children.SingleOrDefault(item => item.IsFolder && SamePath(item.Name, segment));
            if (folder is null) return null;
            parentPath = parentPath.Length == 0 ? segment : parentPath + "/" + segment;
            folders[parentPath] = parentId = folder.Id;
        }
        string name = Path.GetFileName(relative);
        var siblings = await provider.ListAsync(parentId, token).ConfigureAwait(false);
        return siblings.SingleOrDefault(item => !item.IsFolder && SamePath(item.Name, name));
    }
    public async Task ResolveConflictAsync(CloudConflictSnapshot snapshot, CloudConflictChoice choice, CancellationToken token = default)
    {
        if (choice is not CloudConflictChoice.Local and not CloudConflictChoice.Remote) throw new ArgumentOutOfRangeException(nameof(choice));
        await gate.WaitAsync(token).ConfigureAwait(false);
        try { await drawingCommitGate.WaitAsync(token).ConfigureAwait(false); }
        catch { gate.Release(); throw; }
        try
        {
            var records = await ReadConflictsAsync(token).ConfigureAwait(false);
            if (!records.Any(record => record.Id == snapshot.Conflict.Id && record.RelativePath == snapshot.Conflict.RelativePath)) throw new IOException("This conflict has already been resolved.");
            string relative = snapshot.Conflict.RelativePath, path = LocalPath(relative);
            Dictionary<string, string> folders = new(StringComparer.OrdinalIgnoreCase) { [""] = rootId };
            var state = await ReadWorkspaceIndexAsync(token).ConfigureAwait(false) ??
                new(new(StringComparer.OrdinalIgnoreCase), new(StringComparer.OrdinalIgnoreCase));
            var currentRemote = await FindRemoteConflictItemAsync(relative, folders, token).ConfigureAwait(false);
            if (currentRemote?.Id != snapshot.RemoteItem?.Id || currentRemote?.Version != snapshot.RemoteItem?.Version) throw new CloudConflictException();
            await CheckConflictIdentityAsync(relative, currentRemote, state, token).ConfigureAwait(false);
            byte[]? remoteBytes = currentRemote is null ? null : await provider.DownloadAsync(currentRemote, token).ConfigureAwait(false);
            if ((remoteBytes is null ? null : Hash(remoteBytes)) != snapshot.RemoteHash) throw new CloudConflictException();
            if (localWriteGate is not null) await localWriteGate.WaitAsync(token).ConfigureAwait(false);
            bool holdsLocalWriteGate = localWriteGate is not null;
            try
            {
                var current = await ReadCachedDrawingAsync(path, token).ConfigureAwait(false);
                if (current?.Version.ToLowerInvariant() != snapshot.LocalHash) throw new CloudConflictException();
                token.ThrowIfCancellationRequested();
                CloudItem? selectedRemote = currentRemote; byte[]? selected = choice == CloudConflictChoice.Local ? current?.Content : remoteBytes;
                if (selected is not null) ValidateDrawing(selected);
                if (choice == CloudConflictChoice.Local)
                {
                    // The local choice submits these bytes without replacing the cache.
                    // Any newer save remains on disk and is compared with this upload on the next pass.
                    if (holdsLocalWriteGate)
                    {
                        localWriteGate!.Release();
                        holdsLocalWriteGate = false;
                    }
                    InvalidateRemoteIndex();
                    if (selected is null) { if (currentRemote is not null) await provider.DeleteAsync(currentRemote, token).ConfigureAwait(false); selectedRemote = null; }
                    else
                    {
                        string parent = "";
                        foreach (string part in Parent(relative).Split('/', StringSplitOptions.RemoveEmptyEntries))
                        {
                            string next = parent.Length == 0 ? part : parent + "/" + part;
                            if (!folders.ContainsKey(next)) folders[next] = (await provider.CreateFolderAsync(folders[parent], part, token).ConfigureAwait(false)).Id;
                            parent = next;
                        }
                        selectedRemote = await provider.UploadAsync(folders[parent], Path.GetFileName(relative), selected, currentRemote, token).ConfigureAwait(false);
                    }
                }
                else if (selected is null) File.Delete(path);
                else if (writer is AtomicFileDocumentStore)
                {
                    try
                    {
                        if (current is null) await AtomicFileDocumentStore.CreateNewAsync(path, selected, token).ConfigureAwait(false);
                        else await AtomicFileDocumentStore.ReplaceExistingAsync(path, selected, current.Version, token).ConfigureAwait(false);
                    }
                    catch (IOException error) when (error is DocumentFileConflictException or FileNotFoundException or DirectoryNotFoundException ||
                        current is null && (File.Exists(path) || Directory.Exists(path)))
                    { throw new CloudConflictException(); }
                }
                else await writer.WriteAsync(path, selected, token).ConfigureAwait(false);
                if (selected is not null && selectedRemote is not null) state.Files[relative] = new(selectedRemote, Hash(selected)); else state.Files.Remove(relative);
                foreach (var (relativeFolder, folderId) in folders) state.Folders[relativeFolder] = folderId;
                // Once a choice has changed either copy, finish recording it even if the dialog closes.
                await SaveWorkspaceIndexAsync(state.Files, state.Folders, CancellationToken.None).ConfigureAwait(false);
                records.RemoveAll(record => record.Id == snapshot.Conflict.Id);
                await writer.WriteAsync(ConflictIndex, JsonSerializer.SerializeToUtf8Bytes(records), CancellationToken.None).ConfigureAwait(false);
                string directory = ContainedStoragePath.Resolve(statePath + ".conflicts", snapshot.Conflict.Id.ToString("N"));
                if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
            }
            finally { if (holdsLocalWriteGate) localWriteGate!.Release(); }
        }
        finally { drawingCommitGate.Release(); gate.Release(); }
    }
}
