using System.Text.Json;
using ExcalidrawZ.Storage.Documents;

namespace ExcalidrawZ.Storage.Cloud;

public sealed partial class CloudWorkspaceSynchronizer
{
    private sealed record PendingMove(string Source, string Destination, bool Applied = false,
        bool IsFolder = false, Guid? StagingId = null);
    private string MoveJournal => statePath + ".moves.json";

    public Task MoveLocalAsync(string sourcePath, string destinationPath, CancellationToken token = default) =>
        QueueLocalMoveAsync(new(CacheRelativePath(sourcePath, isFolder: false),
            CacheRelativePath(destinationPath, isFolder: false)), token);

    public async Task<string> RenameLocalFolderAsync(string path, string name, CancellationToken token = default)
    {
        string source = CacheRelativePath(path, isFolder: true);
        string destination = CacheRelativePath(Path.Combine(Path.GetDirectoryName(LocalPath(source))!, CloudResponse.Name(name)), isFolder: true);
        await QueueLocalMoveAsync(new(source, destination, IsFolder: true), token).ConfigureAwait(false);
        return LocalPath(destination);
    }

    private async Task QueueLocalMoveAsync(PendingMove move, CancellationToken token)
    {
        if (move.Source == move.Destination) return;
        if (SamePath(move.Source, move.Destination)) move = move with { StagingId = Guid.NewGuid() };
        // The editor can hold the save gate, so it cannot wait on a sync pass
        // that may in turn need that gate.
        if (!await gate.WaitAsync(0, token).ConfigureAwait(false))
            throw new IOException("Wait for the current cloud sync to finish, then try again.");
        if (!drawingCommitGate.Wait(0))
        {
            gate.Release();
            throw new IOException("Wait for the current cloud sync to finish, then try again.");
        }
        try
        {
            if (File.Exists(CacheMoveJournal)) throw new IOException("Wait for the pending cloud relocation to finish first.");
            if (!ExistsExactly(move.Source, move.IsFolder)) throw new FileNotFoundException("The item no longer exists.");
            if (CacheDestinationOccupied(move)) throw new IOException("The destination already exists.");
            if ((await ReadConflictsAsync(token).ConfigureAwait(false)).Any(conflict =>
                IsWithinMove(conflict.RelativePath, move)))
                throw new CloudConflictException();

            var moves = await ReadMovesAsync(token).ConfigureAwait(false);
            if (moves.Any(move => !move.Applied)) throw new IOException("An interrupted cloud move is still being recovered.");
            moves.Add(move);
            await WriteMovesAsync(moves, token).ConfigureAwait(false);
            try { MoveCachedItem(move); }
            catch
            {
                if (!StagedMoveExists(move))
                {
                    moves.RemoveAt(moves.Count - 1);
                    await WriteMovesAsync(moves, CancellationToken.None).ConfigureAwait(false);
                }
                throw;
            }
            moves[^1] = moves[^1] with { Applied = true };
            try { await WriteMovesAsync(moves, CancellationToken.None).ConfigureAwait(false); }
            catch (IOException error)
            {
                // The prepared record is enough to recover, and the caller
                // must still relocate the editor to the file's new path.
                System.Diagnostics.Debug.WriteLine(error.Message);
            }
        }
        finally { drawingCommitGate.Release(); gate.Release(); }
    }

    private string CacheRelativePath(string path, bool isFolder)
    {
        string relative = Path.GetRelativePath(CacheRoot, Path.GetFullPath(path)).Replace('\\', '/');
        _ = LocalPath(relative);
        if (relative == "." || !isFolder && !relative.EndsWith(".excalidraw", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Only cloud drawings can be moved.");
        foreach (string part in relative.Split('/')) CloudResponse.Name(part);
        return relative;
    }

    private async Task<List<PendingMove>> ReadMovesAsync(CancellationToken token)
    {
        var moves = await ReadPublishedJsonAsync<List<PendingMove>>(MoveJournal,
            "The cloud move journal is damaged.", token).ConfigureAwait(false) ?? [];
        foreach (var move in moves)
        {
            if (CacheRelativePath(LocalPath(move.Source), move.IsFolder) != move.Source ||
                CacheRelativePath(LocalPath(move.Destination), move.IsFolder) != move.Destination ||
                move.IsFolder && !SamePath(Parent(move.Source), Parent(move.Destination)))
                throw new InvalidDataException("The cloud move journal contains an invalid path.");
        }
        return moves;
    }

    private Task WriteMovesAsync(List<PendingMove> moves, CancellationToken token) =>
        writer.WriteAsync(MoveJournal, JsonSerializer.SerializeToUtf8Bytes(moves), token);

    private async Task<HashSet<string>> ReplayMovesAsync(Dictionary<string, CloudSyncEntry> state,
        Dictionary<string, string> folders, IProgress<CloudSyncProgress>? progress, CancellationToken token)
    {
        var moves = await ReadMovesAsync(token).ConfigureAwait(false);
        HashSet<string> blocked = new(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in moves.ToArray())
        {
            var move = entry;
            if (!move.Applied)
            {
                if (localWriteGate is not null) await localWriteGate.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    bool sourceExists = ExistsExactly(move.Source, move.IsFolder) || StagedMoveExists(move);
                    if (sourceExists ? CacheDestinationOccupied(move) : !ExistsExactly(move.Destination, move.IsFolder))
                    {
                        Block("The destination of the pending move already exists.");
                        continue;
                    }
                    MoveCachedItem(move);
                    move = entry with { Applied = true };
                    moves[moves.IndexOf(entry)] = move;
                    await WriteMovesAsync(moves, token).ConfigureAwait(false);
                }
                finally { localWriteGate?.Release(); }
            }

            if (IsBlocked(move.Source, blocked) || IsBlocked(move.Destination, blocked))
            {
                Block("An earlier move of this drawing is still pending.");
                continue;
            }
            try
            {
                if (move.IsFolder && folders.TryGetValue(move.Source, out string? originalFolderId))
                {
                    progress?.Report(new(CloudSyncPhase.Processing, move.Destination));
                    InvalidateRemoteIndex();
                    var folder = await RenameRemoteFolderAsync(move, originalFolderId, folders, token).ConfigureAwait(false);
                    RelocateCacheIndex(move, state, folders, originalFolderId, folder.Id);
                }
                else if (!move.IsFolder && state.TryGetValue(move.Source, out var previous))
                {
                    progress?.Report(new(CloudSyncPhase.Processing, move.Destination));
                    InvalidateRemoteIndex();
                    var item = await MoveRemoteDrawingAsync(move, previous, folders, token).ConfigureAwait(false);
                    state.Remove(move.Source);
                    // Remember the acknowledged move before making another request. A
                    // path-based provider's old ID no longer identifies the drawing.
                    state[move.Destination] = previous with { Remote = item with { Version = null } };
                    await SaveWorkspaceIndexAsync(state, folders, CancellationToken.None).ConfigureAwait(false);
                    // Only trust the new revision after comparing it with the previous content.
                    if (Hash(await provider.DownloadAsync(item, token).ConfigureAwait(false)) == previous.LocalHash)
                        state[move.Destination] = previous with { Remote = item };
                }
            }
            catch (CloudConflictException)
            {
                Block("The source version or destination in cloud storage changed. The local move is still pending.");
                continue;
            }

            // A crash after saving the index leaves a replayable operation.
            // The next pass recognizes the provider item or its new index key.
            await SaveWorkspaceIndexAsync(state, folders, token).ConfigureAwait(false);
            moves.Remove(move);
            await WriteMovesAsync(moves, token).ConfigureAwait(false);

            void Block(string message)
            {
                blocked.Add(move.Source);
                blocked.Add(move.Destination);
                // A case-only folder move can still own a staging tree while its destination is occupied.
                if (move.IsFolder && StagingPath(move) is { } staging && Directory.Exists(staging))
                    blocked.Add(Path.GetRelativePath(CacheRoot, staging).Replace('\\', '/'));
                progress?.Report(new(CloudSyncPhase.Failed, move.Destination, message));
            }
        }
        return blocked;
    }

    private async Task<CloudItem> RenameRemoteFolderAsync(PendingMove move, string id,
        Dictionary<string, string> folders, CancellationToken token)
    {
        string parent = await EnsureRemoteMoveFolderAsync(Parent(move.Source), folders, token).ConfigureAwait(false);
        var siblings = await provider.ListAsync(parent, token).ConfigureAwait(false);
        string name = move.Destination.Split('/')[^1];
        var destination = FindMoveSibling(siblings, name);
        if (destination is not null && (destination.Id != id || !destination.IsFolder))
            throw new CloudConflictException();
        if (destination?.Name == name) return destination;
        var source = FindMoveSibling(siblings, move.Source.Split('/')[^1]);
        if (source is not { IsFolder: true } || source.Id != id || source.Name != move.Source.Split('/')[^1])
            throw new CloudConflictException();
        return await provider.MoveAsync(source, parent, name, token).ConfigureAwait(false);
    }

    private async Task<CloudItem> MoveRemoteDrawingAsync(PendingMove move, CloudSyncEntry previous,
        Dictionary<string, string> folders, CancellationToken token)
    {
        string parent = await EnsureRemoteMoveFolderAsync(Parent(move.Destination), folders, token).ConfigureAwait(false);
        string name = move.Destination.Split('/')[^1];
        var siblings = await provider.ListAsync(parent, token).ConfigureAwait(false);
        var destination = FindMoveSibling(siblings, name);
        if (destination is not null && (destination.IsFolder || destination.Id != previous.Remote.Id))
            throw new CloudConflictException();
        if (destination?.Name == name) return destination;
        string originalParent = Parent(move.Source);
        string sourceFolder = originalParent.Length == 0 ? rootId :
            folders.GetValueOrDefault(originalParent) ?? throw new CloudConflictException();
        var sourceSiblings = sourceFolder == parent ? siblings : await provider.ListAsync(sourceFolder, token).ConfigureAwait(false);
        var source = FindMoveSibling(sourceSiblings, previous.Remote.Name);
        // Some providers use content revisions that do not change after a move or rename.
        if (source is not { IsFolder: false } || source.Id != previous.Remote.Id || source.Name != previous.Remote.Name ||
            previous.Remote.Version is { } version && source.Version != version)
            throw new CloudConflictException();
        return await provider.MoveAsync(source, parent, name, token).ConfigureAwait(false);
    }

    private async Task<string> EnsureRemoteMoveFolderAsync(string relative, Dictionary<string, string> folders, CancellationToken token)
    {
        if (relative.Length == 0) return rootId;
        if (folders.TryGetValue(relative, out string? id)) return id;

        string parent = await EnsureRemoteMoveFolderAsync(Parent(relative), folders, token).ConfigureAwait(false);
        string name = relative.Split('/')[^1];
        var children = await provider.ListAsync(parent, token).ConfigureAwait(false);
        var folder = FindMoveSibling(children, name) ?? await provider.CreateFolderAsync(parent, name, token).ConfigureAwait(false);
        if (!folder.IsFolder) throw new CloudConflictException();
        return folders[relative] = folder.Id;
    }

    private static CloudItem? FindMoveSibling(IEnumerable<CloudItem> siblings, string name)
    {
        var matches = siblings.Where(item => SamePath(item.Name, name)).Take(2).ToArray();
        if (matches.Length > 1) throw new CloudConflictException();
        return matches.FirstOrDefault();
    }

    private static bool SamePath(string left, string right) => left.Equals(right, StringComparison.OrdinalIgnoreCase);

    private static bool IsWithinMove(string path, PendingMove move) =>
        MatchesMove(path, move.Source, move.IsFolder) || MatchesMove(path, move.Destination, move.IsFolder);

    private static bool MatchesMove(string path, string source, bool isFolder) =>
        SamePath(path, source) || isFolder && path.StartsWith(source + "/", StringComparison.OrdinalIgnoreCase);

    private static bool IsBlocked(string path, HashSet<string> blocked)
    {
        for (; path.Length > 0; path = Parent(path))
            if (blocked.Contains(path)) return true;
        return false;
    }

    private bool ExistsExactly(string relative, bool folder) => ContainedStoragePath.ExistsWithExactName(LocalPath(relative), folder);

    private string? StagingPath(PendingMove move) => move.StagingId is { } id
        ? LocalPath((Parent(move.Source) is { Length: > 0 } parent ? parent + "/" : "") + ".edz-move-" + id.ToString("N"))
        : null;

    private bool StagedMoveExists(PendingMove move) => StagingPath(move) is { } staging &&
        (move.IsFolder ? Directory.Exists(staging) : File.Exists(staging));

    private bool CacheDestinationOccupied(PendingMove move)
    {
        string destination = LocalPath(move.Destination);
        if (SamePath(move.Source, move.Destination) && !StagedMoveExists(move) && !ExistsExactly(move.Destination, move.IsFolder))
            return move.IsFolder ? File.Exists(destination) : Directory.Exists(destination);
        return File.Exists(destination) || Directory.Exists(destination);
    }

    private void MoveCachedItem(PendingMove move)
    {
        string source = LocalPath(move.Source);
        string destination = LocalPath(move.Destination);
        string? staging = StagingPath(move);
        if (staging is not null && StagedMoveExists(move)) source = staging;
        else if (!ExistsExactly(move.Source, move.IsFolder)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        void Move(string from, string to)
        {
            if (move.IsFolder) Directory.Move(from, to);
            else File.Move(from, to);
        }
        if (staging is not null && source != staging)
        {
            Move(source, staging);
            source = staging;
        }
        Move(source, destination);
    }
}
