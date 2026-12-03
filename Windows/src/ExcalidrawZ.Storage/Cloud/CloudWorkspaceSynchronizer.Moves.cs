using System.Text.Json;

namespace ExcalidrawZ.Storage.Cloud;

public sealed partial class CloudWorkspaceSynchronizer
{
    private sealed record PendingMove(string Source, string Destination, bool Applied = false);
    private string MoveJournal => statePath + ".moves.json";

    public async Task MoveLocalAsync(string sourcePath, string destinationPath, CancellationToken token = default)
    {
        string source = DrawingRelativePath(sourcePath);
        string destination = DrawingRelativePath(destinationPath);
        if (source == destination) return;

        // The editor can hold the save gate, so it cannot wait on a sync pass
        // that may in turn need that gate.
        if (!await gate.WaitAsync(0, token).ConfigureAwait(false))
            throw new IOException("Wait for the current cloud sync to finish, then try again.");
        try
        {
            if (!File.Exists(LocalPath(source))) throw new FileNotFoundException("The drawing no longer exists.");
            if (!source.Equals(destination, StringComparison.OrdinalIgnoreCase) && File.Exists(LocalPath(destination)))
                throw new IOException("The destination already exists.");
            if ((await ReadConflictsAsync(token).ConfigureAwait(false)).Any(conflict =>
                SamePath(conflict.RelativePath, source) || SamePath(conflict.RelativePath, destination)))
                throw new CloudConflictException();

            var moves = await ReadMovesAsync(token).ConfigureAwait(false);
            if (moves.Any(move => !move.Applied)) throw new IOException("An interrupted cloud move is still being recovered.");
            moves.Add(new(source, destination));
            await WriteMovesAsync(moves, token).ConfigureAwait(false);
            try { File.Move(LocalPath(source), LocalPath(destination)); }
            catch
            {
                moves.RemoveAt(moves.Count - 1);
                await WriteMovesAsync(moves, CancellationToken.None).ConfigureAwait(false);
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
        finally { gate.Release(); }
    }

    private string DrawingRelativePath(string path)
    {
        string relative = Path.GetRelativePath(CacheRoot, Path.GetFullPath(path)).Replace('\\', '/');
        _ = LocalPath(relative);
        if (!relative.EndsWith(".excalidraw", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Only cloud drawings can be moved.");
        foreach (string part in relative.Split('/')) CloudResponse.Name(part);
        return relative;
    }

    private async Task<List<PendingMove>> ReadMovesAsync(CancellationToken token)
    {
        if (!File.Exists(MoveJournal)) return [];
        var moves = JsonSerializer.Deserialize<List<PendingMove>>(await File.ReadAllTextAsync(MoveJournal, token).ConfigureAwait(false))
            ?? throw new InvalidDataException("The cloud move journal is damaged.");
        foreach (var move in moves)
        {
            if (DrawingRelativePath(LocalPath(move.Source)) != move.Source ||
                DrawingRelativePath(LocalPath(move.Destination)) != move.Destination)
                throw new InvalidDataException("The cloud move journal contains an invalid drawing path.");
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
                    if (ExistsExactly(move.Source) && !ExistsExactly(move.Destination))
                        File.Move(LocalPath(move.Source), LocalPath(move.Destination));
                    move = entry with { Applied = true };
                    moves[moves.IndexOf(entry)] = move;
                    await WriteMovesAsync(moves, token).ConfigureAwait(false);
                }
                finally { localWriteGate?.Release(); }
            }

            if (blocked.Contains(move.Source) || blocked.Contains(move.Destination))
            {
                Block("An earlier move of this drawing is still pending.");
                continue;
            }
            if (state.TryGetValue(move.Source, out var previous))
            {
                try
                {
                    progress?.Report(new(CloudSyncPhase.Processing, move.Destination));
                    var item = await MoveRemoteDrawingAsync(move, previous, folders, token).ConfigureAwait(false);
                    state.Remove(move.Source);
                    state[move.Destination] = previous with { Remote = item };
                }
                catch (CloudConflictException)
                {
                    Block("The source version or destination in cloud storage changed. The local move is still pending.");
                    continue;
                }
            }

            // A crash after saving the index leaves a replayable operation.
            // The next pass recognizes the provider item or its new index key.
            await writer.WriteAsync(statePath, JsonSerializer.SerializeToUtf8Bytes(new CloudWorkspaceState(state, folders)), token).ConfigureAwait(false);
            moves.Remove(move);
            await WriteMovesAsync(moves, token).ConfigureAwait(false);

            void Block(string message)
            {
                blocked.Add(move.Source);
                blocked.Add(move.Destination);
                progress?.Report(new(CloudSyncPhase.Failed, move.Destination, message));
            }
        }
        return blocked;
    }

    private async Task<CloudItem> MoveRemoteDrawingAsync(PendingMove move, CloudSyncEntry previous,
        Dictionary<string, string> folders, CancellationToken token)
    {
        string parent = await EnsureRemoteMoveFolderAsync(Parent(move.Destination), folders, token).ConfigureAwait(false);
        string name = move.Destination.Split('/')[^1];
        var destination = (await provider.ListAsync(parent, token).ConfigureAwait(false))
            .FirstOrDefault(item => SamePath(item.Name, name));
        if (destination is not null && destination.Id != previous.Remote.Id)
            throw new CloudConflictException();
        CloudItem result = destination?.Name == name
            ? destination
            : await provider.MoveAsync(previous.Remote, parent, name, token).ConfigureAwait(false);
        // A move may change the provider revision. Compare the bytes so a
        // concurrent remote edit still enters the normal conflict path.
        bool unchanged = Hash(await provider.DownloadAsync(result, token).ConfigureAwait(false)) == previous.LocalHash;
        return unchanged ? result : result with { Version = null };
    }

    private async Task<string> EnsureRemoteMoveFolderAsync(string relative, Dictionary<string, string> folders, CancellationToken token)
    {
        if (relative.Length == 0) return rootId;
        if (folders.TryGetValue(relative, out string? id)) return id;

        string parent = await EnsureRemoteMoveFolderAsync(Parent(relative), folders, token).ConfigureAwait(false);
        string name = relative.Split('/')[^1];
        var children = await provider.ListAsync(parent, token).ConfigureAwait(false);
        var folder = children.FirstOrDefault(item => item.IsFolder && SamePath(item.Name, name))
            ?? await provider.CreateFolderAsync(parent, name, token).ConfigureAwait(false);
        return folders[relative] = folder.Id;
    }

    private static bool SamePath(string left, string right) => left.Equals(right, StringComparison.OrdinalIgnoreCase);

    private bool ExistsExactly(string relative)
    {
        string path = LocalPath(relative);
        string directory = Path.GetDirectoryName(path)!;
        return Directory.Exists(directory) && Directory.EnumerateFiles(directory, Path.GetFileName(path))
            .Any(entry => Path.GetFileName(entry).Equals(Path.GetFileName(path), StringComparison.Ordinal));
    }
}
