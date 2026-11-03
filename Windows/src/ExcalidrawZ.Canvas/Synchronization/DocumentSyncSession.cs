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
    private bool isContentDirty;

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

    public bool IsContentDirty
    {
        get
        {
            lock (gate)
            {
                return isContentDirty;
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
            isContentDirty = false;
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

    public bool MarkChanged(string? fileId, long? revision, bool contentDirty = true)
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
            isContentDirty |= contentDirty;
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

    public bool MarkCommitted(DocumentSaveTarget target, long? snapshotRevision, bool includesContent = true)
    {
        lock (gate)
        {
            if (!CanPersistLocked(target))
            {
                return false;
            }

            // A viewport/settings save writes the previous persisted elements. It cannot
            // satisfy a pending content save, even when it captures the latest revision.
            if (!includesContent && isContentDirty)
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
            if (includesContent) isContentDirty = false;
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
            isContentDirty = false;
        }
    }

    private bool CanPersistLocked(DocumentSaveTarget target)
    {
        return pendingLoad is null &&
            generation == target.Generation &&
            string.Equals(loadedFileId, target.FileId, StringComparison.OrdinalIgnoreCase);
    }
}
