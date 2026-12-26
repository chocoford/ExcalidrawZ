using System.Security.Cryptography;
using System.Text.Json;

namespace ExcalidrawZ.Storage.Documents;

public sealed record LockedLibraryFile(LibraryContentFile File, string Version, bool IsUnlocked)
{
    public string Path => File.Path;
    public string Name => File.Name;
}

/// <summary>Security management uses the same file identities and unlock session as the canvas.</summary>
public sealed class LockedContentLibrary(LibraryCatalog catalog, ProtectedDocumentStore documents)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    public Task<IReadOnlyList<LockedLibraryFile>> ListAsync(CancellationToken token = default) => Task.Run(async () =>
    {
        List<LockedLibraryFile> result = [];
        foreach (var file in catalog.ContentFilesIncludingTrash())
        {
            token.ThrowIfCancellationRequested();
            if (!System.IO.File.Exists(file.Path)) continue;
            byte[] bytes = await System.IO.File.ReadAllBytesAsync(file.Path, token).ConfigureAwait(false);
            if (!Domain.Documents.LockedContentEnvelope.IsLocked(bytes)) continue;
            result.Add(new(file, DocumentFileAccess.ComputeVersion(bytes), documents.IsUnlocked(file.Path)));
        }
        return (IReadOnlyList<LockedLibraryFile>)result.OrderByDescending(file => file.File.UpdatedAt).ToArray();
    }, token);

    public async Task<int> UnlockMatchingAsync(string key, CancellationToken token = default)
    {
        int count = 0;
        foreach (var file in await ListAsync(token).ConfigureAwait(false))
        {
            token.ThrowIfCancellationRequested();
            try { await documents.UnlockAsync(file.Path, key, token).ConfigureAwait(false); count++; }
            catch (Exception error) when (error is CryptographicException or InvalidDataException or FileNotFoundException)
            { /* Another key or a damaged drawing must not prevent unlocking the matching files. */ }
        }
        if (count == 0) throw new CryptographicException("This recovery key could not unlock any of your locked drawings.");
        return count;
    }

    public async Task DeleteAfterLostKeyAsync(IReadOnlyList<LockedLibraryFile> reviewed, FileHistoryStore history,
        LibraryBackupStore backups, IReadOnlyList<EncryptedBackupDrawing>? reviewedBackups = null, CancellationToken token = default)
    {
        var current = await ListAsync(token).ConfigureAwait(false);
        var currentBackups = await backups.EncryptedDrawingsAsync(token).ConfigureAwait(false);
        if (current.Count + currentBackups.Count == 0 || current.Count != reviewed.Count || current.Any(file => !reviewed.Any(old => old.File.ItemId == file.File.ItemId && old.Path == file.Path && old.Version == file.Version)) ||
            reviewedBackups is not null && !LibraryBackupStore.SameEncryptedDrawings(reviewedBackups, currentBackups))
            throw new IOException("The locked content changed. Review the affected content and confirm again.");
        foreach (var file in current)
        {
            token.ThrowIfCancellationRequested();
            await DeleteFileAsync(file, history, token).ConfigureAwait(false);
        }
        await backups.DeleteEncryptedDrawingsAsync(reviewedBackups ?? currentBackups, token).ConfigureAwait(false);
        if ((await ListAsync(token).ConfigureAwait(false)).Count > 0) throw new IOException("Some locked content remains. Your saved recovery key has been kept.");
    }

    public async Task DeleteFileAsync(LockedLibraryFile file, FileHistoryStore history, CancellationToken token = default)
    {
        HashSet<Guid> snapshots = [];
        if (catalog.ReadItemMetadata(file.File.ItemId, "history") is { } metadata)
            foreach (var checkpoint in JsonSerializer.Deserialize<Domain.Documents.FileHistoryCheckpoint[]>(metadata, JsonOptions) ?? []) snapshots.Add(checkpoint.ContentId);
        token.ThrowIfCancellationRequested();
        catalog.DeleteProtectedFile(file.File, file.Version);
        await history.DeleteDetachedSnapshotsAsync(snapshots, token).ConfigureAwait(false);
    }
}
