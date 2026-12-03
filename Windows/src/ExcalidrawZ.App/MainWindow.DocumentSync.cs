using System.Text;
using System.Text.Json;
using ExcalidrawZ.App.ViewModels;
using ExcalidrawZ.Canvas.Bridge;
using ExcalidrawZ.Canvas.Synchronization;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Storage.Documents;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private const int SnapshotChunkSize = 65_536;
    private static readonly TimeSpan InitialAutosaveDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan AutosaveThrottle = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan AppStateAutosaveDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan BridgeRequestTimeout = TimeSpan.FromSeconds(30);

    private sealed record PendingDocumentLoad(
        string FileId,
        string MessageId,
        TaskCompletionSource Completion);

    private sealed class PendingDocumentSnapshot(
        DocumentSaveTarget target,
        string requestMessageId,
        string streamId)
    {
        public DocumentSaveTarget Target { get; } = target;
        public string RequestMessageId { get; } = requestMessageId;
        public string StreamId { get; } = streamId;
        public DocumentSnapshotStreamAssembler Stream { get; } = new(streamId);
        public TaskCompletionSource<DocumentSnapshotPayload> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public long? Revision { get; set; }
    }

    private sealed record DocumentSnapshotPayload(byte[] Json, long? Revision);

    private DocumentSyncSession documentSyncSession => activeCanvasSession.Sync;
    private readonly SemaphoreSlim documentTransitionGate = new(1, 1);
    private readonly SemaphoreSlim documentSaveGate = new(1, 1);
    private PendingDocumentLoad? pendingDocumentLoad
    {
        get => activeCanvasSession.PendingLoad;
        set => activeCanvasSession.PendingLoad = value;
    }
    private PendingDocumentSnapshot? pendingDocumentSnapshot
    {
        get => activeCanvasSession.PendingSnapshot;
        set => activeCanvasSession.PendingSnapshot = value;
    }
    private CancellationTokenSource? autosaveCancellation;
    private Task? autosaveTask;
    private CancellationTokenSource? appStateAutosaveCancellation;
    private long appStateAutosaveGeneration;
    private DateTimeOffset? lastSnapshotStartedAt;
    private ExcalidrawDocument? currentDocumentBase
    {
        get => activeCanvasSession.DocumentBase;
        set => activeCanvasSession.DocumentBase = value;
    }
    private string? currentDocumentDiskVersion
    {
        get => activeCanvasSession.DiskVersion;
        set => activeCanvasSession.DiskVersion = value;
    }

    private static void HandleDocumentLoaded(BridgeMessage message, CanvasSession session)
    {
        if (message.CorrelationId is null ||
            !message.Payload.TryGetProperty("fileId", out JsonElement fileIdElement) ||
            fileIdElement.GetString() is not string fileId ||
            !session.Sync.TryConfirmLoad(message.CorrelationId, fileId))
        {
            return;
        }

        PendingDocumentLoad? pending = session.PendingLoad;
        if (pending is not null &&
            string.Equals(pending.MessageId, message.CorrelationId, StringComparison.Ordinal))
        {
            session.PendingLoad = null;
            pending.Completion.TrySetResult();
        }
    }

    private void HandleDocumentChanged(BridgeMessage message, CanvasSession session)
    {
        if (!message.Payload.TryGetProperty("isDirty", out JsonElement isDirtyElement) ||
            isDirtyElement.ValueKind is not JsonValueKind.True)
        {
            return;
        }

        if (session.Room is not null) MarkCollaborationPreviewDirty(session);

        string? fileId = message.Payload.TryGetProperty("fileId", out JsonElement fileIdElement)
            ? fileIdElement.GetString()
            : null;
        long? revision = message.Payload.TryGetProperty("revision", out JsonElement revisionElement) &&
            revisionElement.ValueKind is JsonValueKind.Number &&
            revisionElement.TryGetInt64(out long parsedRevision)
            ? parsedRevision
            : null;

        bool? contentDirty = ReadOptionalBoolean(message.Payload, "contentDirty");
        bool? appStateDirty = ReadOptionalBoolean(message.Payload, "appStateDirty");
        bool hasAppState = message.Payload.TryGetProperty("appState", out JsonElement appState) &&
            appState.ValueKind is JsonValueKind.Object;
        // Only explicitly state-only changes may use the cheaper save path.
        bool shouldPullFullSnapshot = contentDirty != false || appStateDirty != true || !hasAppState;
        if (!session.Sync.MarkChanged(fileId, revision, contentDirty: shouldPullFullSnapshot))
        {
            return;
        }

        if (!ReferenceEquals(activeCanvasSession, session)) return;

        ViewModel.IsDirty = true;
        ViewModel.StatusText = "Unsaved changes";
        MarkCurrentDocumentCoverDirty();

        if (shouldPullFullSnapshot || session.Sync.IsContentDirty)
        {
            CancelScheduledAppStateAutosave();
            ScheduleDocumentAutosave();
        }
        else
        {
            ScheduleAppStateAutosave(appState.Clone());
        }
    }

    private static void HandleDocumentSnapshotStreamStarted(BridgeMessage message, CanvasSession session)
    {
        PendingDocumentSnapshot? pending = FindPendingSnapshot(message.Payload, session);
        if (pending is null ||
            !PayloadMatchesFile(message.Payload, pending.Target.FileId) ||
            !TryReadInt64(message.Payload, "totalBytes", out long totalBytes))
        {
            return;
        }

        try
        {
            pending.Revision = ReadOptionalInt64(message.Payload, "revision");
            pending.Stream.Start(totalBytes);
        }
        catch (Exception exception)
        {
            FailPendingSnapshot(pending, exception);
        }
    }

    private static void HandleDocumentSnapshotStreamChunk(BridgeMessage message, CanvasSession session)
    {
        PendingDocumentSnapshot? pending = FindPendingSnapshot(message.Payload, session);
        if (pending is null ||
            !message.Payload.TryGetProperty("index", out JsonElement indexElement) ||
            !indexElement.TryGetInt32(out int index) ||
            !message.Payload.TryGetProperty("base64", out JsonElement base64Element) ||
            base64Element.GetString() is not string base64)
        {
            return;
        }

        try
        {
            pending.Stream.Append(index, base64);
        }
        catch (Exception exception)
        {
            FailPendingSnapshot(pending, exception);
        }
    }

    private static void HandleDocumentSnapshotStreamFinished(BridgeMessage message, CanvasSession session)
    {
        PendingDocumentSnapshot? pending = FindPendingSnapshot(message.Payload, session);
        if (pending is null ||
            !PayloadMatchesFile(message.Payload, pending.Target.FileId) ||
            !TryReadInt64(message.Payload, "totalBytes", out long totalBytes) ||
            !message.Payload.TryGetProperty("sha256", out JsonElement hashElement) ||
            hashElement.GetString() is not string sha256)
        {
            return;
        }

        try
        {
            long? revision = ReadOptionalInt64(message.Payload, "revision") ?? pending.Revision;
            byte[] bytes = pending.Stream.Finish(totalBytes, sha256);
            pending.Completion.TrySetResult(new DocumentSnapshotPayload(bytes, revision));
        }
        catch (Exception exception)
        {
            FailPendingSnapshot(pending, exception);
        }
    }

    private static void HandleDocumentSnapshotStreamFailed(BridgeMessage message, CanvasSession session)
    {
        PendingDocumentSnapshot? pending = FindPendingSnapshot(message.Payload, session);
        if (pending is null)
        {
            return;
        }

        string error = message.Payload.TryGetProperty("message", out JsonElement errorElement)
            ? errorElement.GetString() ?? "Snapshot stream failed."
            : "Snapshot stream failed.";
        FailPendingSnapshot(pending, new InvalidOperationException(error));
    }

    private static void HandleDirectDocumentSnapshot(BridgeMessage message, CanvasSession session)
    {
        PendingDocumentSnapshot? pending = session.PendingSnapshot;
        if (pending is null ||
            !string.Equals(
                pending.RequestMessageId,
                message.CorrelationId,
                StringComparison.Ordinal) ||
            !PayloadMatchesFile(message.Payload, pending.Target.FileId) ||
            !message.Payload.TryGetProperty("document", out JsonElement document))
        {
            return;
        }

        byte[] bytes = Encoding.UTF8.GetBytes(document.GetRawText());
        pending.Completion.TrySetResult(new DocumentSnapshotPayload(
            bytes,
            ReadOptionalInt64(message.Payload, "revision")));
    }

    private static bool HandleDocumentSyncError(BridgeMessage message, CanvasSession session)
    {
        string error = message.Payload.TryGetProperty("message", out JsonElement errorElement)
            ? errorElement.GetString() ?? "Canvas bridge failed."
            : "Canvas bridge failed.";

        PendingDocumentLoad? load = session.PendingLoad;
        if (load is not null &&
            string.Equals(load.MessageId, message.CorrelationId, StringComparison.Ordinal))
        {
            session.Sync.FailLoad(load.MessageId);
            session.PendingLoad = null;
            load.Completion.TrySetException(new InvalidOperationException(error));
            return true;
        }

        PendingDocumentSnapshot? snapshot = session.PendingSnapshot;
        if (snapshot is not null &&
            string.Equals(snapshot.RequestMessageId, message.CorrelationId, StringComparison.Ordinal))
        {
            FailPendingSnapshot(snapshot, new InvalidOperationException(error));
            return true;
        }

        return false;
    }

    private async Task<bool> SaveCanvasDocumentAsync(CanvasSession session, string reason)
    {
        await documentSaveGate.WaitAsync();
        try
        {
            if (!session.Sync.IsDirty)
            {
                return true;
            }

            DocumentSaveTarget? target = session.Sync.CaptureSaveTarget(session.DocumentPath);
            if (target is null || session.IsFaulted || !session.IsReady)
            {
                return !session.Sync.IsDirty;
            }

            ExcalidrawDocument baseDocument = session.DocumentBase ??
                ExcalidrawDocument.Parse(Encoding.UTF8.GetString((await documentStore.ReadAsync(target.Path)).Content));
            string expectedDiskVersion = session.DiskVersion ??
                throw new InvalidOperationException("The current document has no disk version.");
            if (ReferenceEquals(activeCanvasSession, session))
            {
                CancelScheduledAppStateAutosave();
                ViewModel.StatusText = "Saving…";
            }
            lastSnapshotStartedAt = DateTimeOffset.UtcNow;

            DocumentSnapshotPayload snapshot = await RequestDocumentSnapshotAsync(session, target);
            if (!session.Sync.CanPersist(target))
            {
                return false;
            }

            string snapshotJson = Encoding.UTF8.GetString(snapshot.Json);
            ExcalidrawDocument scene = ExcalidrawDocument.Parse(snapshotJson);
            ExcalidrawDocument merged = baseDocument.WithSceneSnapshot(scene.Root);
            byte[] mergedBytes = Encoding.UTF8.GetBytes(merged.ToJson(writeIndented: false));
            await DocumentFileAccess.EnsureUnchangedAsync(target.Path, expectedDiskVersion);
            if (!session.Sync.CanPersist(target))
            {
                return false;
            }
            string writtenVersion = await documentStore.WriteWithVersionAsync(
                target.Path,
                mergedBytes);

            if (!session.Sync.CanPersist(target))
            {
                return false;
            }

            session.DocumentBase = merged;
            session.DiskVersion = writtenVersion;
            bool isCurrentRevisionSaved = session.Sync.MarkCommitted(
                target,
                snapshot.Revision);
            if (ReferenceEquals(activeCanvasSession, session))
            {
                ViewModel.IsDirty = session.Sync.IsDirty;
                ViewModel.StatusText = isCurrentRevisionSaved
                    ? "Document saved"
                    : "Saving newer changes…";
                RefreshDocumentAfterSave(target.Path);
            }
            if (session.Room is null) await RecordSavedFileHistoryAsync(target, baseDocument, merged);
            return isCurrentRevisionSaved;
        }
        catch (Exception exception)
        {
            if (ReferenceEquals(activeCanvasSession, session))
            {
                ViewModel.IsDirty = session.Sync.IsDirty;
                ViewModel.StatusText = $"Save failed: {exception.Message}";
            }
            return false;
        }
        finally
        {
            documentSaveGate.Release();
        }
    }

    private async Task<bool> FlushCurrentDocumentAsync(string reason)
    {
        CancelScheduledAutosave();
        CancelScheduledAppStateAutosave();
        activeCanvasSession.PreviewDelay?.Cancel();
        // A crashed cloud surface cannot produce a native snapshot. Keep the
        // cached cover and let navigation/reentry establish a fresh connection.
        if (activeCanvasSession is { Room: not null, IsFaulted: true }) return true;
        // A scheduled save may commit the drawing while navigation waits for the local save gate.
        if (documentSyncSession.IsDirty && !await SaveCanvasDocumentAsync(activeCanvasSession, reason)) return false;
        await CacheCurrentCollaborationPreviewAsync();
        return true;
    }

    private async Task LoadDocumentIntoCanvasAsync(string path, ExcalidrawDocument document)
    {
        CanvasSession session = activeCanvasSession;
        if (isDisposed || canvasHost is null) throw new OperationCanceledException("The canvas is closed.");
        // Keep the editor session distinct from its path, which can be renamed or reused by another file.
        string fileId = Guid.NewGuid().ToString("D");
        BridgeMessage message = BridgeMessage.Create(BridgeEvents.OpenDocument, new
        {
            document = document.Root,
            fileName = Path.GetFileName(path),
            fileId,
        });
        var request = session.Sync.BeginLoad(fileId, message.MessageId, path);
        PendingDocumentLoad pending = new(request.FileId, request.MessageId,
            new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        session.PendingLoad = pending;
        try
        {
            session.Host.Send(message);
            await pending.Completion.Task.WaitAsync(BridgeRequestTimeout);
            if (isDisposed) throw new OperationCanceledException("The canvas is closed.");
        }
        catch
        {
            session.Sync.FailLoad(request.MessageId);
            throw;
        }
        finally { if (ReferenceEquals(session.PendingLoad, pending)) session.PendingLoad = null; }
    }

    private static async Task<DocumentSnapshotPayload> RequestDocumentSnapshotAsync(
        CanvasSession session, DocumentSaveTarget target)
    {
        string streamId = Guid.NewGuid().ToString("D");
        BridgeMessage message = BridgeMessage.Create(
            BridgeEvents.RequestSnapshot,
            new
            {
                fileId = target.FileId,
                streamId,
                chunkSize = SnapshotChunkSize,
                includeFiles = true,
            });
        PendingDocumentSnapshot pending = new(target, message.MessageId, streamId);
        session.PendingSnapshot = pending;

        try
        {
            session.Host.Send(message);
            return await pending.Completion.Task.WaitAsync(BridgeRequestTimeout);
        }
        finally
        {
            if (ReferenceEquals(session.PendingSnapshot, pending))
            {
                session.PendingSnapshot = null;
            }
        }
    }

    private void ScheduleDocumentAutosave()
    {
        if (isDisposed || activeCanvasSession.IsFaulted || autosaveTask is { IsCompleted: false })
        {
            return;
        }

        TimeSpan delay = InitialAutosaveDelay;
        if (lastSnapshotStartedAt is DateTimeOffset lastSnapshot)
        {
            TimeSpan remaining = AutosaveThrottle - (DateTimeOffset.UtcNow - lastSnapshot);
            if (remaining > TimeSpan.Zero)
            {
                delay = remaining;
            }
        }

        autosaveCancellation = new CancellationTokenSource();
        CancellationToken cancellationToken = autosaveCancellation.Token;
        autosaveTask = RunScheduledAutosaveAsync(activeCanvasSession, delay, cancellationToken);
    }

    private async Task RunScheduledAutosaveAsync(CanvasSession session, TimeSpan delay, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(delay, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            await SaveCanvasDocumentAsync(session, "stateChangedThrottled");
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            autosaveTask = null;
            autosaveCancellation?.Dispose();
            autosaveCancellation = null;
            if (documentSyncSession.IsDirty && !isDisposed)
            {
                ScheduleDocumentAutosave();
            }
        }
    }

    private void CancelScheduledAutosave()
    {
        autosaveCancellation?.Cancel();
    }

    private void ScheduleAppStateAutosave(JsonElement appState)
    {
        CancelScheduledAppStateAutosave();
        long generation = ++appStateAutosaveGeneration;
        CancellationTokenSource cancellation = new();
        appStateAutosaveCancellation = cancellation;
        _ = RunScheduledAppStateAutosaveAsync(
            appState,
            generation,
            cancellation);
    }

    private async Task RunScheduledAppStateAutosaveAsync(
        JsonElement appState,
        long generation,
        CancellationTokenSource cancellation)
    {
        try
        {
            await Task.Delay(AppStateAutosaveDelay, cancellation.Token);
            await SaveAppStateOnlyAsync(appState, generation);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            if (ReferenceEquals(appStateAutosaveCancellation, cancellation))
            {
                appStateAutosaveCancellation = null;
            }
            cancellation.Dispose();
        }
    }

    private async Task SaveAppStateOnlyAsync(JsonElement appState, long generation)
    {
        await documentSaveGate.WaitAsync();
        try
        {
            if (generation != appStateAutosaveGeneration)
            {
                return;
            }

            if (documentSyncSession.IsContentDirty)
            {
                ScheduleDocumentAutosave();
                return;
            }

            DocumentSaveTarget? target = documentSyncSession.CaptureSaveTarget(currentDocumentPath);
            if (target is null)
            {
                return;
            }

            ExcalidrawDocument baseDocument = currentDocumentBase ??
                ExcalidrawDocument.Parse(Encoding.UTF8.GetString((await documentStore.ReadAsync(target.Path)).Content));
            string expectedDiskVersion = currentDocumentDiskVersion ??
                throw new InvalidOperationException("The current document has no disk version.");
            ExcalidrawDocument merged = baseDocument.WithAppState(appState);
            if (!documentSyncSession.CanPersist(target) || documentSyncSession.IsContentDirty)
            {
                return;
            }

            byte[] mergedBytes = Encoding.UTF8.GetBytes(merged.ToJson(writeIndented: false));
            await DocumentFileAccess.EnsureUnchangedAsync(target.Path, expectedDiskVersion);
            if (!documentSyncSession.CanPersist(target) || documentSyncSession.IsContentDirty)
            {
                return;
            }
            string writtenVersion = await documentStore.WriteWithVersionAsync(target.Path, mergedBytes);
            if (!documentSyncSession.CanPersist(target))
            {
                return;
            }

            currentDocumentBase = merged;
            currentDocumentDiskVersion = writtenVersion;
            documentSyncSession.MarkCommitted(target, snapshotRevision: null, includesContent: false);
            ViewModel.IsDirty = documentSyncSession.IsDirty;
            ViewModel.StatusText = documentSyncSession.IsDirty
                ? "Unsaved changes"
                : "Document saved";
            RefreshDocumentAfterSave(target.Path, invalidateCover: false);
        }
        catch (Exception exception)
        {
            ViewModel.StatusText = $"Save failed: {exception.Message}";
        }
        finally
        {
            documentSaveGate.Release();
        }
    }

    private void CancelScheduledAppStateAutosave()
    {
        appStateAutosaveGeneration++;
        appStateAutosaveCancellation?.Cancel();
    }

    private void RefreshDocumentAfterSave(string path, bool invalidateCover = true)
    {
        SidebarDocumentItem? document = ViewModel.RecentDocuments.FirstOrDefault(
            item => string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase));
        document?.RefreshAfterSave(invalidateCover);
        QueueCloudUpload(path);
        if (invalidateCover)
        {
            if (string.Equals(path, currentDocumentPath, StringComparison.OrdinalIgnoreCase))
            {
                currentDocumentCoverNeedsRefresh = false;
            }
            QueueMissingFileCovers();
        }
    }

    private static PendingDocumentSnapshot? FindPendingSnapshot(JsonElement payload, CanvasSession session)
    {
        if (session.PendingSnapshot is not PendingDocumentSnapshot pending ||
            !payload.TryGetProperty("streamId", out JsonElement streamIdElement) ||
            streamIdElement.GetString() is not string streamId ||
            !string.Equals(pending.StreamId, streamId, StringComparison.Ordinal))
        {
            return null;
        }

        return pending;
    }

    private static void FailPendingSnapshot(PendingDocumentSnapshot pending, Exception exception)
    {
        pending.Completion.TrySetException(exception);
    }

    private static bool PayloadMatchesFile(JsonElement payload, string fileId)
    {
        return payload.TryGetProperty("fileId", out JsonElement fileIdElement) &&
            string.Equals(fileIdElement.GetString(), fileId, StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryReadInt64(JsonElement payload, string name, out long value)
    {
        value = 0;
        return payload.TryGetProperty(name, out JsonElement element) &&
            element.ValueKind is JsonValueKind.Number &&
            element.TryGetInt64(out value);
    }

    private static long? ReadOptionalInt64(JsonElement payload, string name)
    {
        return TryReadInt64(payload, name, out long value) ? value : null;
    }

    private static bool? ReadOptionalBoolean(JsonElement payload, string name)
    {
        if (!payload.TryGetProperty(name, out JsonElement value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null,
        };
    }
}
