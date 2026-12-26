namespace ExcalidrawZ.Canvas.Synchronization;

public sealed record DocumentLoadRequest(
    string FileId,
    string MessageId,
    long Generation,
    string Path,
    bool IsReadOnly = false);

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
    private string? loadedPath;
    private DocumentLoadRequest? pendingLoad;
    private long? latestRevision;
    private long changeSequence;
    private bool isDirty;
    private bool isContentDirty;
    private bool isReadOnly;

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

    // The editor's identity stays stable when only the native file name changes.
    public string? LoadedPath
    {
        get
        {
            lock (gate)
            {
                return loadedPath;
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

    public DocumentLoadRequest BeginLoad(string fileId, string messageId, string? path = null, bool readOnly = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileId);
        ArgumentException.ThrowIfNullOrWhiteSpace(messageId);
        ArgumentException.ThrowIfNullOrWhiteSpace(path ?? fileId);

        lock (gate)
        {
            generation++;
            pendingLoad = new DocumentLoadRequest(fileId, messageId, generation, path ?? fileId, readOnly);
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
            loadedPath = pendingLoad.Path;
            isReadOnly = pendingLoad.IsReadOnly;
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
                // The renderer may already have applied part of the attempted scene.
                ResetLocked();
            }
        }
    }

    public bool MarkChanged(string? fileId, long? revision, bool contentDirty = true)
    {
        lock (gate)
        {
            if (isReadOnly || pendingLoad is not null ||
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
            if (isReadOnly || pendingLoad is not null || loadedFileId is null || path is null ||
                !string.Equals(loadedPath, path, StringComparison.OrdinalIgnoreCase))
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

    public bool TryRelocate(string previousPath, string destination)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(previousPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        lock (gate)
        {
            if (isReadOnly || pendingLoad is not null || loadedFileId is null ||
                !string.Equals(loadedPath, previousPath, StringComparison.OrdinalIgnoreCase)) return false;
            generation++;
            loadedPath = destination;
            return true;
        }
    }

    public bool CanPersist(DocumentSaveTarget target)
    {
        lock (gate)
        {
            return CanPersistLocked(target);
        }
    }

    public bool CanPersistAppState(DocumentSaveTarget target)
    {
        lock (gate)
        {
            return CanPersistLocked(target) && isDirty && !isContentDirty &&
                changeSequence == target.ExpectedChangeSequence;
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
            ResetLocked();
        }
    }

    private void ResetLocked()
    {
        generation++;
        loadedFileId = null;
        loadedPath = null;
        pendingLoad = null;
        latestRevision = null;
        changeSequence = 0;
        isDirty = false;
        isContentDirty = false;
        isReadOnly = false;
    }

    private bool CanPersistLocked(DocumentSaveTarget target)
    {
        return !isReadOnly && pendingLoad is null &&
            generation == target.Generation &&
            string.Equals(loadedFileId, target.FileId, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(loadedPath, target.Path, StringComparison.OrdinalIgnoreCase);
    }
}
