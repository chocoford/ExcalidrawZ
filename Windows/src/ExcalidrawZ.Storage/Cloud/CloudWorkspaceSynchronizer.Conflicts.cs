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
        string json;
        try
        {
            // The index is published by atomic replacement. Keep this read from blocking that replacement on Windows.
            using var reader = new StreamReader(new FileStream(ConflictIndex, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096, useAsync: true));
            json = await reader.ReadToEndAsync(token).ConfigureAwait(false);
        }
        catch (IOException exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return [];
        }
        var records = JsonSerializer.Deserialize<List<CloudPendingConflict>>(json) ?? throw new InvalidDataException("The cloud conflict index is damaged.");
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
        string path = LocalPath(conflict.RelativePath);
        byte[]? local = File.Exists(path) ? await File.ReadAllBytesAsync(path, token).ConfigureAwait(false) : null;
        byte[]? theirs = item is null ? null : await provider.DownloadAsync(item, token).ConfigureAwait(false);
        return new(conflict, local, theirs, item, local is null ? null : Hash(local), theirs is null ? null : Hash(theirs));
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
        try
        {
            var records = await ReadConflictsAsync(token).ConfigureAwait(false);
            if (!records.Any(record => record.Id == snapshot.Conflict.Id && record.RelativePath == snapshot.Conflict.RelativePath)) throw new IOException("This conflict has already been resolved.");
            string relative = snapshot.Conflict.RelativePath, path = LocalPath(relative);
            Dictionary<string, string> folders = new(StringComparer.OrdinalIgnoreCase) { [""] = rootId };
            var currentRemote = await FindRemoteConflictItemAsync(relative, folders, token).ConfigureAwait(false);
            if (currentRemote?.Id != snapshot.RemoteItem?.Id || currentRemote?.Version != snapshot.RemoteItem?.Version) throw new CloudConflictException();
            byte[]? remoteBytes = currentRemote is null ? null : await provider.DownloadAsync(currentRemote, token).ConfigureAwait(false);
            if ((remoteBytes is null ? null : Hash(remoteBytes)) != snapshot.RemoteHash) throw new CloudConflictException();
            if (localWriteGate is not null) await localWriteGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                byte[]? current = File.Exists(path) ? await File.ReadAllBytesAsync(path, token).ConfigureAwait(false) : null;
                if ((current is null ? null : Hash(current)) != snapshot.LocalHash) throw new CloudConflictException();
                CloudItem? selectedRemote = currentRemote; byte[]? selected = choice == CloudConflictChoice.Local ? current : remoteBytes;
                if (selected is not null)
                {
                    if (ExcalidrawZ.Domain.Documents.LockedContentEnvelope.IsLocked(selected)) _ = ExcalidrawZ.Domain.Documents.LockedContentEnvelope.Inspect(selected);
                    else _ = DrawingSceneImporter.Read(selected, ".excalidraw");
                }
                if (choice == CloudConflictChoice.Local)
                {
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
                else await writer.WriteAsync(path, selected, token).ConfigureAwait(false);
                var state = File.Exists(statePath) ? JsonSerializer.Deserialize<CloudWorkspaceState>(await File.ReadAllTextAsync(statePath, token).ConfigureAwait(false)) : null;
                state ??= new(new(StringComparer.OrdinalIgnoreCase), folders);
                if (selected is not null && selectedRemote is not null) state.Files[relative] = new(selectedRemote, Hash(selected)); else state.Files.Remove(relative);
                foreach (var (relativeFolder, folderId) in folders) state.Folders[relativeFolder] = folderId;
                await writer.WriteAsync(statePath, JsonSerializer.SerializeToUtf8Bytes(state), token).ConfigureAwait(false);
                records.RemoveAll(record => record.Id == snapshot.Conflict.Id);
                await writer.WriteAsync(ConflictIndex, JsonSerializer.SerializeToUtf8Bytes(records), token).ConfigureAwait(false);
                string directory = ContainedStoragePath.Resolve(statePath + ".conflicts", snapshot.Conflict.Id.ToString("N"));
                if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
            }
            finally { localWriteGate?.Release(); }
        }
        finally { gate.Release(); }
    }
}
