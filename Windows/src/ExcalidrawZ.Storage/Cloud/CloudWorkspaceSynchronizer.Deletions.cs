using System.Text.Json;

namespace ExcalidrawZ.Storage.Cloud;

public sealed partial class CloudWorkspaceSynchronizer
{
    private sealed record PendingDeletion(string RelativePath, string ItemId, string? Version);
    private string DeletionJournal => statePath + ".deletions.json";

    public async Task DeleteLocalDrawingAsync(string path, Action<string> recycle, CancellationToken token = default)
    {
        string relative = CacheRelativePath(path, isFolder: false);
        if (!await gate.WaitAsync(0, token).ConfigureAwait(false))
            throw new IOException("Wait for the current cloud sync to finish, then try again.");
        if (!drawingCommitGate.Wait(0))
        {
            gate.Release();
            throw new IOException("Wait for the current cloud sync to finish, then try again.");
        }
        try
        {
            if (!File.Exists(LocalPath(relative))) throw new FileNotFoundException("The drawing no longer exists.");
            if ((await ReadMovesAsync(token).ConfigureAwait(false)).Any(move => IsWithinMove(relative, move)) ||
                File.Exists(CacheMoveJournal))
                throw new IOException("Wait for the cloud move to finish before deleting this drawing.");
            if ((await ReadConflictsAsync(token).ConfigureAwait(false)).Any(conflict => SamePath(conflict.RelativePath, relative)))
                throw new CloudConflictException();
            var state = await ReadWorkspaceIndexAsync(token).ConfigureAwait(false);
            if (state is null || !state.Files.TryGetValue(relative, out var entry))
            {
                recycle(LocalPath(relative));
                return;
            }

            var deletions = await ReadDeletionsAsync(token).ConfigureAwait(false);
            deletions[entry.Remote.Id] = new(relative, entry.Remote.Id, entry.Remote.Version);
            await SaveDeletionsAsync(deletions, token).ConfigureAwait(false);
            try { recycle(LocalPath(relative)); }
            catch
            {
                deletions.Remove(entry.Remote.Id);
                await SaveDeletionsAsync(deletions, CancellationToken.None).ConfigureAwait(false);
                throw;
            }
        }
        finally { drawingCommitGate.Release(); gate.Release(); }
    }

    private async Task<Dictionary<string, PendingDeletion>> ReadDeletionsAsync(CancellationToken token)
    {
        var deletions = await ReadPublishedJsonAsync<List<PendingDeletion>>(DeletionJournal,
            "The cloud deletion journal is damaged.", token).ConfigureAwait(false) ?? [];
        foreach (var deletion in deletions)
            if (CacheRelativePath(LocalPath(deletion.RelativePath), isFolder: false) != deletion.RelativePath ||
                string.IsNullOrWhiteSpace(deletion.ItemId))
                throw new InvalidDataException("The cloud deletion journal contains an invalid drawing.");
        return deletions.ToDictionary(item => item.ItemId, StringComparer.Ordinal);
    }

    private Task SaveDeletionsAsync(Dictionary<string, PendingDeletion> deletions, CancellationToken token) =>
        writer.WriteAsync(DeletionJournal, JsonSerializer.SerializeToUtf8Bytes(deletions.Values), token);
}
