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
    private sealed class AutosaveDeferredException : Exception { }
    private sealed record PendingAppStateSave(DocumentSaveTarget Target, JsonElement AppState);

    private DocumentSyncSession documentSyncSession => activeCanvasSession.Sync;
    private readonly SemaphoreSlim documentTransitionGate = new(1, 1);
    private readonly SemaphoreSlim documentSaveGate = new(1, 1);
    private PendingDocumentLoad? pendingDocumentLoad => activeCanvasSession.PendingLoad;
    private CancellationTokenSource? autosaveCancellation;
    private Task? autosaveTask;
    private CancellationTokenSource? appStateAutosaveCancellation;
    private DateTimeOffset? lastSnapshotStartedAt;
    private ExcalidrawDocument? currentDocumentBase => activeCanvasSession.DocumentBase;
    private string? currentDocumentDiskVersion => activeCanvasSession.DiskVersion;

    private static bool HandleDocumentLoaded(BridgeMessage message, CanvasSession session)
    {
        if (session.PendingLoad is not { } pending ||
            !string.Equals(pending.MessageId, message.CorrelationId, StringComparison.Ordinal) ||
            !message.Payload.TryGetProperty("fileId", out JsonElement fileIdElement) ||
            fileIdElement.GetString() is not string fileId ||
            !session.Sync.TryConfirmLoad(pending.MessageId, fileId)) return false;

        session.PendingLoad = null;
        pending.Completion.TrySetResult();
        return true;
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
        ViewModel.StatusText = AppText.Get("UnsavedChanges_a710c2b");
        MarkCurrentDocumentCoverDirty();

        if (shouldPullFullSnapshot || session.Sync.IsContentDirty)
        {
            session.LatestAppStateSave = null;
            CancelScheduledAppStateAutosave();
            ScheduleDocumentAutosave();
        }
        else
        {
            ScheduleAppStateAutosave(session, appState);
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

        if (message.Payload.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.String &&
            code.GetString() == "autosaveDeferred")
        {
            FailPendingSnapshot(pending, new AutosaveDeferredException());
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

    private async Task<bool> SaveCanvasDocumentAsync(
        CanvasSession session,
        PendingAppStateSave? appStateSave = null,
        bool deferWhileDrawing = false,
        CancellationToken cancellationToken = default)
    {
        if (session.DeletedDrawing is not null) return true;
        await documentSaveGate.WaitAsync(cancellationToken);
        DocumentSaveTarget? target = null;
        try
        {
            if (!session.Sync.IsDirty)
            {
                return true;
            }

            // Closing can use the same viewport save as autosave when it still covers the latest change.
            if (appStateSave is null && session.LatestAppStateSave is { } latest &&
                session.Sync.CanPersistAppState(latest.Target))
                appStateSave = latest;

            target = appStateSave?.Target ?? session.Sync.CaptureSaveTarget(session.DocumentPath);
            if (target is null || session.IsFaulted || !session.IsReady)
            {
                return !session.Sync.IsDirty;
            }

            if (appStateSave is not null && !session.Sync.CanPersistAppState(target)) return false;
            string expectedDiskVersion = session.DiskVersion ??
                throw new InvalidOperationException(AppText.Get("TheCurrentDocumentHasNo_e98ce94"));
            ExcalidrawDocument baseDocument = session.DocumentBase ??
                ExcalidrawDocument.Parse(Encoding.UTF8.GetString((await documentStore.ReadAsync(target.Path, cancellationToken)).Content));

            bool includesContent = appStateSave is null;
            DocumentSnapshotPayload? snapshot = null;
            ExcalidrawDocument merged;
            if (appStateSave is null)
            {
                if (ReferenceEquals(activeCanvasSession, session))
                {
                    CancelScheduledAppStateAutosave();
                    if (!deferWhileDrawing) ViewModel.StatusText = AppText.Get("Saving_23e3929");
                }
                lastSnapshotStartedAt = DateTimeOffset.UtcNow;
                snapshot = await RequestDocumentSnapshotAsync(session, target, deferWhileDrawing);
                if (deferWhileDrawing && ReferenceEquals(activeCanvasSession, session))
                    ViewModel.StatusText = AppText.Get("Saving_23e3929");
                merged = baseDocument.WithSceneSnapshot(ExcalidrawDocument.Parse(Encoding.UTF8.GetString(snapshot.Json)).Root);
            }
            else
            {
                merged = baseDocument.WithAppState(appStateSave.AppState);
            }

            byte[] mergedBytes = Encoding.UTF8.GetBytes(merged.ToJson(writeIndented: false));
            if (includesContent ? !session.Sync.CanPersist(target) : !session.Sync.CanPersistAppState(target)) return false;
            string writtenVersion = await documentStore.ReplaceExistingAsync(
                target.Path, mergedBytes, expectedDiskVersion, cancellationToken);

            if (!session.Sync.CanPersist(target)) return false;

            session.SetDocumentBaseline(merged, writtenVersion);
            bool isCurrentRevisionSaved = session.Sync.MarkCommitted(target, snapshot?.Revision, includesContent);
            if (isCurrentRevisionSaved) session.LatestAppStateSave = null;
            if (!isDisposed && ReferenceEquals(activeCanvasSession, session))
            {
                ViewModel.IsDirty = session.Sync.IsDirty;
                ViewModel.StatusText = !session.Sync.IsDirty
                    ? AppText.Get("DocumentSaved_e81ddea")
                    : AppText.Get(includesContent ? "SavingNewerChanges_91f301f" : "UnsavedChanges_a710c2b");
                RefreshDocumentAfterSave(target.Path, invalidateCover: includesContent);
            }
            if (includesContent && session.Room is null) await RecordSavedFileHistoryAsync(target, baseDocument, merged);
            return isCurrentRevisionSaved;
        }
        catch (Exception exception) when (exception is not AutosaveDeferredException &&
            (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested))
        {
            RememberMissingSaveTarget(session, target, exception);
            if (!isDisposed && !cancellationToken.IsCancellationRequested && ReferenceEquals(activeCanvasSession, session) &&
                (appStateSave is null || session.Sync.CanPersistAppState(appStateSave.Target)))
            {
                ViewModel.IsDirty = session.Sync.IsDirty;
                ViewModel.StatusText = AppText.Format("SaveFailed_ca59c7d", exception.Message);
            }
            return false;
        }
        finally
        {
            documentSaveGate.Release();
        }
    }

    private async Task<bool> FlushCurrentDocumentAsync(bool recoverMissing = false, bool allowDiscard = false)
    {
        CancelScheduledAutosave();
        CancelScheduledAppStateAutosave();
        activeCanvasSession.PreviewDelay?.Cancel();
        // A crashed cloud surface cannot produce a native snapshot. Keep the
        // cached cover and let navigation/reentry establish a fresh connection.
        if (activeCanvasSession is { Room: not null, IsFaulted: true }) return true;
        // A scheduled save may commit the drawing while navigation waits for the local save gate.
        CanvasSession session = activeCanvasSession;
        if (session.Sync.IsDirty &&
            (IsSaveTargetStillMissing(session) || !await SaveCanvasDocumentAsync(session)) &&
            (!recoverMissing || !IsSaveTargetStillMissing(session) ||
             !await RecoverMissingDrawingAsync(session, allowDiscard))) return false;
        await CacheCurrentCollaborationPreviewAsync();
        return true;
    }

    private async Task LoadDocumentIntoCanvasAsync(string path, ExcalidrawDocument document)
    {
        CanvasSession session = activeCanvasSession;
        if (isDisposed || canvasHost is null) throw new OperationCanceledException("The canvas is closed.");
        // Keep the editor session distinct from its path, which can be renamed or reused by another file.
        string fileId = Guid.NewGuid().ToString("D");
        bool readOnly = session.DeletedDrawing is not null;
        BridgeMessage message = BridgeMessage.Create(BridgeEvents.OpenDocument, new
        {
            document = document.Root,
            fileName = Path.GetFileName(path),
            fileId,
            readOnly,
        });
        CancelScheduledAppStateAutosave();
        var request = session.Sync.BeginLoad(fileId, message.MessageId, path, readOnly);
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
        CanvasSession session, DocumentSaveTarget target, bool deferWhileDrawing = false)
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
                deferWhileDrawing,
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

    private void ScheduleDocumentAutosave(TimeSpan? retryDelay = null)
    {
        if (isDisposed || activeCanvasSession.IsFaulted || autosaveTask is { IsCompleted: false } ||
            IsSaveTargetStillMissing(activeCanvasSession))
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
        autosaveTask = RunScheduledAutosaveAsync(activeCanvasSession, retryDelay ?? delay, cancellationToken);
    }

    private async Task RunScheduledAutosaveAsync(CanvasSession session, TimeSpan delay, CancellationToken cancellationToken)
    {
        TimeSpan? retryDelay = null;
        try
        {
            await Task.Delay(delay, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            // Navigation may cancel the timer, but a snapshot already in progress must finish.
            await SaveCanvasDocumentAsync(session, deferWhileDrawing: true, cancellationToken: CancellationToken.None);
        }
        catch (AutosaveDeferredException) { retryDelay = TimeSpan.FromMilliseconds(300); }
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
                ScheduleDocumentAutosave(retryDelay);
            }
        }
    }

    private void CancelScheduledAutosave()
    {
        autosaveCancellation?.Cancel();
    }

    private void ScheduleAppStateAutosave(CanvasSession session, JsonElement appState)
    {
        CancelScheduledAppStateAutosave();
        if (IsSaveTargetStillMissing(session) ||
            session.Sync.CaptureSaveTarget(session.DocumentPath) is not { } target) return;

        CancellationTokenSource cancellation = new();
        appStateAutosaveCancellation = cancellation;
        PendingAppStateSave pending = new(target, appState.Clone());
        session.LatestAppStateSave = pending;
        _ = RunScheduledAppStateAutosaveAsync(session, pending, cancellation);
    }

    private async Task RunScheduledAppStateAutosaveAsync(
        CanvasSession session,
        PendingAppStateSave pending,
        CancellationTokenSource cancellation)
    {
        try
        {
            await Task.Delay(AppStateAutosaveDelay, cancellation.Token);
            await SaveCanvasDocumentAsync(session, pending, cancellationToken: cancellation.Token);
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

    private static void RememberMissingSaveTarget(CanvasSession session, DocumentSaveTarget? target, Exception error)
    {
        if (target is not null && error is FileNotFoundException or DirectoryNotFoundException &&
            session.Sync.CanPersist(target) && !File.Exists(target.Path))
            session.MissingSavePath = target.Path;
    }

    private static bool IsSaveTargetStillMissing(CanvasSession session) =>
        session.MissingSavePath is { } path &&
        string.Equals(path, session.DocumentPath, StringComparison.OrdinalIgnoreCase) && !File.Exists(path);

    private void CancelScheduledAppStateAutosave() => appStateAutosaveCancellation?.Cancel();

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
