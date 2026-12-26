using System.Text.Json;

namespace ExcalidrawZ.Storage.Cloud;

public sealed record CloudCacheRelocation(string Source, string Destination, bool IsFolder)
{
    public string? DestinationFor(string path)
    {
        if (path.Equals(Source, StringComparison.OrdinalIgnoreCase)) return Destination;
        return IsFolder && path.StartsWith(Source + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            ? Destination + path[Source.Length..]
            : null;
    }
}

public sealed partial class CloudWorkspaceSynchronizer
{
    private string CacheMoveJournal => statePath + ".relocation.json";

    private async Task ReconcileRemoteRelocationsAsync(
        Dictionary<string, CloudSyncEntry> state, Dictionary<string, string> previousFolders,
        Dictionary<string, CloudItem> remote, Dictionary<string, string> folders, HashSet<string> blocked,
        List<CloudCacheRelocation> relocated, IProgress<CloudSyncProgress>? progress, CancellationToken token)
    {
        var folderMoves = MatchRemotePaths(previousFolders.Where(pair => pair.Key.Length > 0),
            folders.Where(pair => pair.Key.Length > 0)).OrderBy(pair => pair.Destination.Count(c => c == '/')).ToArray();
        List<PendingMove> movedFolders = [];
        foreach (var (original, destination) in folderMoves)
        {
            string source = original;
            foreach (PendingMove ancestor in movedFolders) source = RebasedPath(source, ancestor) ?? source;
            if (source == destination) continue;
            var move = new PendingMove(source, destination, IsFolder: true);
            if (await TryMoveRemoteCacheAsync(move, state, previousFolders, blocked, relocated, progress, token).ConfigureAwait(false))
                movedFolders.Add(move);
        }

        foreach (var (source, destination) in MatchRemotePaths(
            state.Select(pair => KeyValuePair.Create(pair.Key, pair.Value.Remote.Id)),
            remote.Select(pair => KeyValuePair.Create(pair.Key, pair.Value.Id))).ToArray())
        {
            await TryMoveRemoteCacheAsync(new(source, destination), state, previousFolders, blocked,
                relocated, progress, token).ConfigureAwait(false);
        }
    }

    private static IEnumerable<(string Source, string Destination)> MatchRemotePaths(
        IEnumerable<KeyValuePair<string, string>> previous, IEnumerable<KeyValuePair<string, string>> remote)
    {
        // Providers can expose the same item more than once. An ambiguous ID
        // cannot safely identify a move.
        var previousById = previous.GroupBy(pair => pair.Value, StringComparer.Ordinal)
            .Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single().Key, StringComparer.Ordinal);
        foreach (var group in remote.GroupBy(pair => pair.Value, StringComparer.Ordinal))
        {
            if (group.Count() != 1 || !previousById.TryGetValue(group.Key, out string? source)) continue;
            string destination = group.Single().Key;
            if (source != destination) yield return (source, destination);
        }
    }

    private async Task<bool> TryMoveRemoteCacheAsync(PendingMove move, Dictionary<string, CloudSyncEntry> state,
        Dictionary<string, string> folders, HashSet<string> blocked, List<CloudCacheRelocation> relocated,
        IProgress<CloudSyncProgress>? progress, CancellationToken token)
    {
        bool caseOnly = SamePath(move.Source, move.Destination);
        if (IsBlocked(move.Source, blocked) || IsBlocked(move.Destination, blocked) ||
            !caseOnly && (MatchesMove(move.Destination, move.Source, move.IsFolder) ||
                (move.IsFolder ? folders.ContainsKey(move.Destination) : state.ContainsKey(move.Destination))))
            return Block();
        if (localTransitionGate is not null && !await localTransitionGate.WaitAsync(0, token).ConfigureAwait(false))
            return Block();
        try
        {
            if (localWriteGate is not null) await localWriteGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (CacheDestinationOccupied(move) || (await ReadConflictsAsync(token).ConfigureAwait(false)).Any(conflict =>
                    MatchesMove(conflict.RelativePath, move.Destination, move.IsFolder) &&
                    !MatchesMove(conflict.RelativePath, move.Source, move.IsFolder))) return Block();
                if (caseOnly) move = move with { StagingId = Guid.NewGuid() };
                await writer.WriteAsync(CacheMoveJournal, JsonSerializer.SerializeToUtf8Bytes(move), token).ConfigureAwait(false);
                await ApplyCacheRelocationAsync(move, state, folders, relocated).ConfigureAwait(false);
                return true;
            }
            finally { localWriteGate?.Release(); }
        }
        finally { localTransitionGate?.Release(); }

        bool Block()
        {
            blocked.Add(move.Source);
            blocked.Add(move.Destination);
            progress?.Report(new(CloudSyncPhase.Failed, move.Source,
                "A path change from cloud storage is pending because its destination is occupied or in use."));
            return false;
        }
    }

    private async Task RecoverCacheRelocationAsync(Dictionary<string, CloudSyncEntry> state,
        Dictionary<string, string> folders, List<CloudCacheRelocation> relocated, CancellationToken token)
    {
        var move = await ReadPublishedJsonAsync<PendingMove>(CacheMoveJournal,
            "The cloud relocation journal is damaged.", token).ConfigureAwait(false);
        if (move is null) return;
        if (CacheRelativePath(LocalPath(move.Source), move.IsFolder) != move.Source ||
            CacheRelativePath(LocalPath(move.Destination), move.IsFolder) != move.Destination ||
            move.IsFolder && !SamePath(move.Source, move.Destination) &&
            MatchesMove(move.Destination, move.Source, isFolder: true))
            throw new InvalidDataException("The cloud relocation journal contains an invalid path.");
        if (localTransitionGate is not null && !await localTransitionGate.WaitAsync(0, token).ConfigureAwait(false))
            throw new IOException("Wait for the current drawing to finish opening before resuming cloud sync.");
        try
        {
            if (localWriteGate is not null) await localWriteGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                bool sourceExists = ExistsExactly(move.Source, move.IsFolder) || StagedMoveExists(move);
                if (sourceExists && CacheDestinationOccupied(move))
                    throw new IOException("The destination of the pending cloud relocation already exists.");
                await ApplyCacheRelocationAsync(move, state, folders, relocated).ConfigureAwait(false);
            }
            finally { localWriteGate?.Release(); }
        }
        finally { localTransitionGate?.Release(); }
    }

    private async Task ApplyCacheRelocationAsync(PendingMove move, Dictionary<string, CloudSyncEntry> state,
        Dictionary<string, string> folders, List<CloudCacheRelocation> relocated)
    {
        // After publishing the journal, finish the filesystem/index transition even
        // if sync is canceled. A process shutdown can replay the journal.
        MoveCachedItem(move);
        RelocateCacheIndex(move, state, folders);
        var conflicts = await ReadConflictsAsync(CancellationToken.None).ConfigureAwait(false);
        bool updated = false;
        for (int i = 0; i < conflicts.Count; i++)
        {
            if (RebasedPath(conflicts[i].RelativePath, move) is not { } destination || destination == conflicts[i].RelativePath) continue;
            conflicts[i] = conflicts[i] with { RelativePath = destination };
            updated = true;
        }
        if (updated)
            await writer.WriteAsync(ConflictIndex, JsonSerializer.SerializeToUtf8Bytes(conflicts), CancellationToken.None).ConfigureAwait(false);

        var relocation = new CloudCacheRelocation(LocalPath(move.Source), LocalPath(move.Destination), move.IsFolder);
        if (cacheRelocated is not null) await cacheRelocated(relocation).ConfigureAwait(false);
        await SaveWorkspaceIndexAsync(state, folders, CancellationToken.None).ConfigureAwait(false);
        File.Delete(CacheMoveJournal);
        relocated.Add(relocation);
    }

    private Task SaveWorkspaceIndexAsync(Dictionary<string, CloudSyncEntry> state, Dictionary<string, string> folders, CancellationToken token) =>
        writer.WriteAsync(statePath, JsonSerializer.SerializeToUtf8Bytes(new CloudWorkspaceState(state, folders)), token);

    private void RelocateCacheIndex(PendingMove move, Dictionary<string, CloudSyncEntry> state,
        Dictionary<string, string> folders, string? oldFolderId = null, string? newFolderId = null)
    {
        string RewriteId(string id) => oldFolderId is null || newFolderId is null
            ? id : provider.RelocateDescendantId(id, oldFolderId, newFolderId);
        if (move.IsFolder)
        {
            foreach (string path in folders.Keys.Where(path => MatchesMove(path, move.Source, isFolder: true)).ToArray())
            {
                folders.Remove(path, out string? id);
                folders[RebasedPath(path, move)!] = SamePath(path, move.Source) && newFolderId is not null ? newFolderId : RewriteId(id!);
            }
        }
        foreach (string path in state.Keys.Where(path => MatchesMove(path, move.Source, move.IsFolder)).ToArray())
        {
            state.Remove(path, out CloudSyncEntry? entry);
            string destination = RebasedPath(path, move)!;
            state[destination] = entry! with
            {
                Remote = entry!.Remote with { Id = RewriteId(entry.Remote.Id), Name = destination.Split('/')[^1] },
            };
        }
    }

    private static string? RebasedPath(string path, PendingMove move) =>
        MatchesMove(path, move.Source, move.IsFolder) ? move.Destination + path[move.Source.Length..] : null;
}
