using System.Text;
using ExcalidrawZ.Domain.Documents;

namespace ExcalidrawZ.Storage.Documents;

public sealed class FileHistoryRestoreException(bool originalRestored, Exception loadError, Exception? rollbackError = null) : IOException(
    originalRestored
        ? $"The checkpoint could not be opened; the previous drawing was restored. {loadError.Message}"
        : $"The canvas could not reload. Previous contents are preserved in history. Reopen the drawing. {rollbackError?.Message}", loadError)
{
    public bool OriginalRestored { get; } = originalRestored;
}

public sealed class FileHistoryRestorer(FileHistoryStore history, IAtomicDocumentStore writer)
{
    public async Task RestoreAsync(string path, ExcalidrawDocument restored, string expectedVersion,
        Func<ExcalidrawDocument, string, Task>? reloadCanvas = null, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(restored);
        // Keep the caller's context because reloading can touch a native canvas view.
        var original = writer is ProtectedDocumentStore protectedReader
            ? await protectedReader.ReadAsync(path, token) : await DocumentFileAccess.ReadAsync(path, token);
        if (original.Version != expectedVersion) throw new DocumentFileConflictException(path);
        var originalDocument = ExcalidrawDocument.Parse(Encoding.UTF8.GetString(original.Content).TrimStart('\uFEFF'));
        var checkpoints = await history.LoadAsync(path, token);
        var latest = checkpoints.Count > 0 ? checkpoints[0] : null;
        bool hasRecoveryAnchor = latest?.ContentHash == DocumentFileAccess.ComputeVersion(Encoding.UTF8.GetBytes(originalDocument.ToJson()));
        if (hasRecoveryAnchor)
        {
            try { await history.ReadDocumentAsync(path, latest!, token); }
            catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException)
            { hasRecoveryAnchor = false; }
        }
        if (!hasRecoveryAnchor) await history.RecordAsync(path, originalDocument, token: token);

        byte[] bytes = Encoding.UTF8.GetBytes(restored.ToJson());
        string restoredVersion = await ReplaceDrawingAsync(path, bytes, original.Version, token);
        if (reloadCanvas is null) return;
        try { await reloadCanvas(restored, restoredVersion); }
        catch (Exception loadError)
        {
            // Once the replacement is published, cancellation must not prevent recovering the original bytes.
            try
            {
                string rollbackVersion = await ReplaceDrawingAsync(path, original.Content, restoredVersion, CancellationToken.None);
                await reloadCanvas(originalDocument, rollbackVersion);
            }
            catch (Exception rollbackError) { throw new FileHistoryRestoreException(false, loadError, rollbackError); }
            throw new FileHistoryRestoreException(true, loadError);
        }
    }

    private async Task<string> ReplaceDrawingAsync(string path, byte[] bytes, string version, CancellationToken token)
    {
        if (writer is ProtectedDocumentStore protectedWriter)
            return await protectedWriter.ReplaceExistingAsync(path, bytes, version, token);
        if (writer is AtomicFileDocumentStore)
            await AtomicFileDocumentStore.ReplaceExistingAsync(path, bytes, version, token);
        else
        {
            await DocumentFileAccess.EnsureUnchangedAsync(path, version, token);
            await writer.WriteAsync(path, bytes, token);
        }
        return DocumentFileAccess.ComputeVersion(bytes);
    }
}
