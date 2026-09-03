namespace ExcalidrawZ.Canvas.Synchronization;

public sealed record DocumentLoadRequest(
    string FileId,
    string MessageId,
    long Generation);

public sealed record DocumentSaveTarget(
    string FileId,
    string Path,
    long Generation,
    long ExpectedChangeSequence,
    long? ExpectedRevision);

/// <summary>
/// Tracks the identity boundary between the native document and the scene that
/// the embedded editor has confirmed it loaded.
/// </summary>
public sealed class DocumentSyncSession
{
    private readonly object gate = new();
    private long generation;
    private string? loadedFileId;
    private DocumentLoadRequest? pendingLoad;
    private long? latestRevision;
    private long changeSequence;
    private bool isDirty;

    public string? LoadedFileId
    {
        get
        {
            lock (gate)
            {
                return loadedFileId;
            }
        }
    }

    public bool IsDirty
    {
        get
        {
            lock (gate)
            {
                return isDirty;
            }
        }
    }

    public DocumentLoadRequest BeginLoad(string fileId, string messageId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileId);
        ArgumentException.ThrowIfNullOrWhiteSpace(messageId);

        lock (gate)
        {
            generation++;
            pendingLoad = new DocumentLoadRequest(fileId, messageId, generation);
            return pendingLoad;
        }
    }

    public bool TryConfirmLoad(string correlationId, string fileId)
    {
        lock (gate)
        {
            if (pendingLoad is null ||
                !string.Equals(pendingLoad.MessageId, correlationId, StringComparison.Ordinal) ||
                !string.Equals(pendingLoad.FileId, fileId, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            loadedFileId = pendingLoad.FileId;
            pendingLoad = null;
            latestRevision = null;
            changeSequence = 0;
            isDirty = false;
            return true;
        }
    }

    public void FailLoad(string messageId)
    {
        lock (gate)
        {
            if (string.Equals(pendingLoad?.MessageId, messageId, StringComparison.Ordinal))
            {
                pendingLoad = null;
            }
        }
    }

    public bool MarkChanged(string? fileId, long? revision)
    {
        lock (gate)
        {
            if (pendingLoad is not null ||
                loadedFileId is null ||
                !string.Equals(loadedFileId, fileId, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (revision is not null)
            {
                latestRevision = Math.Max(latestRevision ?? revision.Value, revision.Value);
            }
            changeSequence++;
            isDirty = true;
            return true;
        }
    }

    public DocumentSaveTarget? CaptureSaveTarget(string? path)
    {
        lock (gate)
        {
            if (pendingLoad is not null || loadedFileId is null || path is null ||
                !string.Equals(loadedFileId, path, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return new DocumentSaveTarget(
                loadedFileId,
                path,
                generation,
                changeSequence,
                latestRevision);
        }
    }

    public bool CanPersist(DocumentSaveTarget target)
    {
        lock (gate)
        {
            return pendingLoad is null &&
                generation == target.Generation &&
                string.Equals(loadedFileId, target.FileId, StringComparison.OrdinalIgnoreCase);
        }
    }

    public bool MarkCommitted(DocumentSaveTarget target, long? snapshotRevision)
    {
        lock (gate)
        {
            if (!CanPersistLocked(target))
            {
                return false;
            }

            if (changeSequence != target.ExpectedChangeSequence)
            {
                return false;
            }

            if (snapshotRevision is not null &&
                latestRevision is not null &&
                snapshotRevision.Value < latestRevision.Value)
            {
                return false;
            }

            isDirty = false;
            if (snapshotRevision is not null)
            {
                latestRevision = Math.Max(latestRevision ?? snapshotRevision.Value, snapshotRevision.Value);
            }
            return true;
        }
    }

    public void Reset()
    {
        lock (gate)
        {
            generation++;
            loadedFileId = null;
            pendingLoad = null;
            latestRevision = null;
            changeSequence = 0;
            isDirty = false;
        }
    }

    private bool CanPersistLocked(DocumentSaveTarget target)
    {
        return pendingLoad is null &&
            generation == target.Generation &&
            string.Equals(loadedFileId, target.FileId, StringComparison.OrdinalIgnoreCase);
    }
}
