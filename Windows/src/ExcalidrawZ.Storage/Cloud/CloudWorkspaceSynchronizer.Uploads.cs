using System.Text.Json;
using ExcalidrawZ.Domain.Documents;

namespace ExcalidrawZ.Storage.Cloud;

public sealed partial class CloudWorkspaceSynchronizer
{
    private sealed record PendingUpload(string RelativePath, string ParentId, string? ItemId, string? BaseHash, string SentHash)
    {
        public bool Matches(CloudItem item, string parent, CloudSyncEntry? previous, string hash) =>
            SentHash == hash && (ItemId is null
                ? previous is null && ParentId == parent
                : ItemId == item.Id && previous?.Remote.Id == ItemId && previous.LocalHash == BaseHash);
    }

    private async Task<UploadJournal> OpenUploadJournalAsync(CancellationToken token)
    {
        string path = statePath + ".uploads.json";
        var records = await ReadPublishedJsonAsync<List<PendingUpload>>(path, "The cloud upload journal is damaged.", token)
            .ConfigureAwait(false) ?? [];
        foreach (var entry in records)
            if (entry is null || CacheRelativePath(LocalPath(entry.RelativePath), isFolder: false) != entry.RelativePath ||
                string.IsNullOrWhiteSpace(entry.ParentId) || entry.SentHash is not { Length: 64 } || !entry.SentHash.All(Uri.IsHexDigit))
                throw new InvalidDataException("The cloud upload journal contains an invalid drawing.");
        return new(path, writer, records.ToDictionary(entry => entry.RelativePath, StringComparer.OrdinalIgnoreCase));
    }

    private sealed class UploadJournal(string path, IAtomicDocumentStore writer, Dictionary<string, PendingUpload> pending)
    {
        private readonly ILookup<string?, PendingUpload> originalItems = pending.Values
            .Where(entry => entry.ItemId is not null).ToLookup(entry => entry.ItemId, StringComparer.Ordinal);
        private readonly HashSet<string> acknowledged = new(StringComparer.OrdinalIgnoreCase);

        public IEnumerable<PendingUpload> Pending => pending.Values;

        public PendingUpload? Find(string relativePath, string itemId, bool matchById)
        {
            var atPath = pending.GetValueOrDefault(relativePath);
            if (atPath is not null || !matchById) return atPath;
            var matches = originalItems[itemId];
            return matches.Count() == 1 ? matches.Single() : null;
        }

        public void Acknowledge(string? relativePath)
        {
            if (relativePath is not null) acknowledged.Add(relativePath);
        }

        public Task RecordAttemptAsync(PendingUpload upload, CancellationToken token)
        {
            pending[upload.RelativePath] = upload;
            acknowledged.Remove(upload.RelativePath);
            return WriteAsync(token);
        }

        // Only discard attempts after their outcomes have been saved in the workspace index.
        public Task RemoveAcknowledgedAsync()
        {
            if (acknowledged.Count == 0) return Task.CompletedTask;
            foreach (string relativePath in acknowledged) pending.Remove(relativePath);
            return WriteAsync(CancellationToken.None);
        }

        private Task WriteAsync(CancellationToken token) =>
            writer.WriteAsync(path, JsonSerializer.SerializeToUtf8Bytes(pending.Values), token);
    }
}
