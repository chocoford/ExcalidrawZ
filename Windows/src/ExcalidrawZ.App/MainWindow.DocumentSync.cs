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

    private readonly DocumentSyncSession documentSyncSession = new();
    private readonly SemaphoreSlim documentTransitionGate = new(1, 1);
    private readonly SemaphoreSlim documentSaveGate = new(1, 1);
    private PendingDocumentLoad? pendingDocumentLoad;
    private PendingDocumentSnapshot? pendingDocumentSnapshot;
    private CancellationTokenSource? autosaveCancellation;
    private Task? autosaveTask;
    private CancellationTokenSource? appStateAutosaveCancellation;
    private long appStateAutosaveGeneration;
    private DateTimeOffset? lastSnapshotStartedAt;
    private ExcalidrawDocument? currentDocumentBase;
    private string? currentDocumentDiskVersion;

    private void HandleDocumentLoaded(BridgeMessage message)
    {
        if (message.CorrelationId is null ||
            !message.Payload.TryGetProperty("fileId", out JsonElement fileIdElement) ||
            fileIdElement.GetString() is not string fileId ||
            !documentSyncSession.TryConfirmLoad(message.CorrelationId, fileId))
        {
            return;
        }

        PendingDocumentLoad? pending = pendingDocumentLoad;
        if (pending is not null &&
            string.Equals(pending.MessageId, message.CorrelationId, StringComparison.Ordinal))
        {
            pendingDocumentLoad = null;
            pending.Completion.TrySetResult();
        }
    }

    private void HandleDocumentChanged(BridgeMessage message)
    {
        if (!message.Payload.TryGetProperty("isDirty", out JsonElement isDirtyElement) ||
            isDirtyElement.ValueKind is not JsonValueKind.True)
        {
            return;
        }

        if (currentCollaborationRoom is not null) MarkCollaborationPreviewDirty();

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
        if (!documentSyncSession.MarkChanged(fileId, revision, contentDirty: shouldPullFullSnapshot))
        {
            return;
        }

        ViewModel.IsDirty = true;
        ViewModel.StatusText = "Unsaved changes";
        MarkCurrentDocumentCoverDirty();

        if (shouldPullFullSnapshot || documentSyncSession.IsContentDirty)
        {
            CancelScheduledAppStateAutosave();
            ScheduleDocumentAutosave();
        }
        else
        {
            ScheduleAppStateAutosave(appState.Clone());
        }
    }

    private void HandleDocumentSnapshotStreamStarted(BridgeMessage message)
    {
        PendingDocumentSnapshot? pending = FindPendingSnapshot(message.Payload);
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

    private void HandleDocumentSnapshotStreamChunk(BridgeMessage message)
    {
        PendingDocumentSnapshot? pending = FindPendingSnapshot(message.Payload);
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

    private void HandleDocumentSnapshotStreamFinished(BridgeMessage message)
    {
        PendingDocumentSnapshot? pending = FindPendingSnapshot(message.Payload);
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

    private void HandleDocumentSnapshotStreamFailed(BridgeMessage message)
    {
        PendingDocumentSnapshot? pending = FindPendingSnapshot(message.Payload);
        if (pending is null)
        {
            return;
        }

        string error = message.Payload.TryGetProperty("message", out JsonElement errorElement)
            ? errorElement.GetString() ?? "Snapshot stream failed."
            : "Snapshot stream failed.";
        FailPendingSnapshot(pending, new InvalidOperationException(error));
    }

    private void HandleDirectDocumentSnapshot(BridgeMessage message)
    {
        PendingDocumentSnapshot? pending = pendingDocumentSnapshot;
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

    private bool HandleDocumentSyncError(BridgeMessage message)
    {
        string error = message.Payload.TryGetProperty("message", out JsonElement errorElement)
            ? errorElement.GetString() ?? "Canvas bridge failed."
            : "Canvas bridge failed.";

        PendingDocumentLoad? load = pendingDocumentLoad;
        if (load is not null &&
            string.Equals(load.MessageId, message.CorrelationId, StringComparison.Ordinal))
        {
            documentSyncSession.FailLoad(load.MessageId);
            pendingDocumentLoad = null;
            load.Completion.TrySetException(new InvalidOperationException(error));
            return true;
        }

        PendingDocumentSnapshot? snapshot = pendingDocumentSnapshot;
        if (snapshot is not null &&
            string.Equals(snapshot.RequestMessageId, message.CorrelationId, StringComparison.Ordinal))
        {
            FailPendingSnapshot(snapshot, new InvalidOperationException(error));
            return true;
        }

        return false;
    }

    private async Task<bool> SaveCurrentDocumentAsync(bool force, string reason)
    {
        await documentSaveGate.WaitAsync();
        try
        {
            if (!force && !documentSyncSession.IsDirty)
            {
                return true;
            }

            DocumentSaveTarget? target = documentSyncSession.CaptureSaveTarget(currentDocumentPath);
            if (target is null || canvasHost is null || !ViewModel.IsCanvasReady)
            {
                return !documentSyncSession.IsDirty;
            }

            ExcalidrawDocument baseDocument = currentDocumentBase ??
                ExcalidrawDocument.Parse(await File.ReadAllTextAsync(target.Path));
            string expectedDiskVersion = currentDocumentDiskVersion ??
                throw new InvalidOperationException("The current document has no disk version.");
            CancelScheduledAppStateAutosave();
            ViewModel.StatusText = "Saving…";
            lastSnapshotStartedAt = DateTimeOffset.UtcNow;

            DocumentSnapshotPayload snapshot = await RequestDocumentSnapshotAsync(target);
            if (!documentSyncSession.CanPersist(target))
            {
                return false;
            }

            string snapshotJson = Encoding.UTF8.GetString(snapshot.Json);
            ExcalidrawDocument scene = ExcalidrawDocument.Parse(snapshotJson);
            ExcalidrawDocument merged = baseDocument.WithSceneSnapshot(scene.Root);
            byte[] mergedBytes = Encoding.UTF8.GetBytes(merged.ToJson(writeIndented: false));
            await DocumentFileAccess.EnsureUnchangedAsync(target.Path, expectedDiskVersion);
            if (!documentSyncSession.CanPersist(target))
            {
                return false;
            }
            await documentStore.WriteAsync(
                target.Path,
                mergedBytes);

            if (!documentSyncSession.CanPersist(target))
            {
                return false;
            }

            currentDocumentBase = merged;
            currentDocumentDiskVersion = DocumentFileAccess.ComputeVersion(mergedBytes);
            bool isCurrentRevisionSaved = documentSyncSession.MarkCommitted(
                target,
                snapshot.Revision);
            ViewModel.IsDirty = documentSyncSession.IsDirty;
            ViewModel.StatusText = isCurrentRevisionSaved
                ? "Document saved"
                : "Saving newer changes…";
            RefreshDocumentAfterSave(target.Path);
            await RecordSavedFileHistoryAsync(target, baseDocument, merged);
            return isCurrentRevisionSaved;
        }
        catch (Exception exception)
        {
            ViewModel.IsDirty = documentSyncSession.IsDirty;
            ViewModel.StatusText = $"Save failed: {exception.Message}";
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
        collaborationPreviewDelay?.Cancel();
        if (documentSyncSession.IsDirty && !await SaveCurrentDocumentAsync(force: true, reason)) return false;
        await CacheCurrentCollaborationPreviewAsync();
        return true;
    }

    private async Task LoadDocumentIntoCanvasAsync(string path, ExcalidrawDocument document)
    {
        if (isDisposed || canvasHost is null) throw new OperationCanceledException("The canvas is closed.");
        // Keep the editor session distinct from its path, which can be renamed or reused by another file.
        string fileId = Guid.NewGuid().ToString("D");
        BridgeMessage message = BridgeMessage.Create(BridgeEvents.OpenDocument, new
        {
            document = document.Root,
            fileName = Path.GetFileName(path),
            fileId,
        });
        var request = documentSyncSession.BeginLoad(fileId, message.MessageId, path);
        PendingDocumentLoad pending = new(request.FileId, request.MessageId,
            new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        pendingDocumentLoad = pending;
        try
        {
            canvasHost.Send(message);
            await pending.Completion.Task.WaitAsync(BridgeRequestTimeout);
            if (isDisposed) throw new OperationCanceledException("The canvas is closed.");
        }
        catch
        {
            documentSyncSession.FailLoad(request.MessageId);
            throw;
        }
        finally { if (ReferenceEquals(pendingDocumentLoad, pending)) pendingDocumentLoad = null; }
    }

    private async Task<DocumentSnapshotPayload> RequestDocumentSnapshotAsync(
        DocumentSaveTarget target)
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
        pendingDocumentSnapshot = pending;

        try
        {
            canvasHost!.Send(message);
            return await pending.Completion.Task.WaitAsync(BridgeRequestTimeout);
        }
        finally
        {
            if (ReferenceEquals(pendingDocumentSnapshot, pending))
            {
                pendingDocumentSnapshot = null;
            }
        }
    }

    private void ScheduleDocumentAutosave()
    {
        if (autosaveTask is { IsCompleted: false })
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
        autosaveTask = RunScheduledAutosaveAsync(delay, cancellationToken);
    }

    private async Task RunScheduledAutosaveAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(delay, cancellationToken);
            await SaveCurrentDocumentAsync(force: false, "stateChangedThrottled");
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
                ExcalidrawDocument.Parse(await File.ReadAllTextAsync(target.Path));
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
            await documentStore.WriteAsync(target.Path, mergedBytes);
            if (!documentSyncSession.CanPersist(target))
            {
                return;
            }

            currentDocumentBase = merged;
            currentDocumentDiskVersion = DocumentFileAccess.ComputeVersion(mergedBytes);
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
        if (invalidateCover)
        {
            if (string.Equals(path, currentDocumentPath, StringComparison.OrdinalIgnoreCase))
            {
                currentDocumentCoverNeedsRefresh = false;
            }
            QueueMissingFileCovers();
        }
    }

    private PendingDocumentSnapshot? FindPendingSnapshot(JsonElement payload)
    {
        if (pendingDocumentSnapshot is not PendingDocumentSnapshot pending ||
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
