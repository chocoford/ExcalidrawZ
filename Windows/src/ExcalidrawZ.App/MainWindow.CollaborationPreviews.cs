using ExcalidrawZ.App.ViewModels;
using ExcalidrawZ.Canvas.Bridge;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Storage.Documents;
using System.Text.Json;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private readonly CollaborationPreviewStore collaborationPreviewStore;
    private readonly SemaphoreSlim collaborationPreviewGate = new(1, 1);
    private readonly CancellationTokenSource collaborationPreviewLifetime = new();
    private CancellationTokenSource? collaborationPreviewDelay;
    private Task? collaborationPreviewTask;
    private bool collaborationPreviewDirty;
    private long collaborationPreviewRevision;

    private bool HasPendingCollaborationPreview => collaborationPreviewDirty || collaborationPreviewTask is { IsCompleted: false };

    private void InitializeCollaborationPreview(CollaborationRoomItem room) =>
        room.PreviewDocument ??= SidebarDocumentItem.FromPath(collaborationPreviewStore.GetPath(room.RoomId),
            room.RoleText, room.UpdatedAt.UtcDateTime, room.Name);

    private IEnumerable<SidebarDocumentItem> CoverDocuments => ViewModel.RecentDocuments.Concat(
        ViewModel.CollaborationRooms.Select(room => room.PreviewDocument).OfType<SidebarDocumentItem>());

    private string GetCoverSourcePath(SidebarDocumentItem document)
    {
        if (File.Exists(document.Path)) return document.Path;
        // Existing owned rooms can generate their first cover from their saved local scene.
        return ViewModel.CollaborationRooms.FirstOrDefault(room => ReferenceEquals(room.PreviewDocument, document))
            ?.LocalDocumentPath ?? document.Path;
    }

    private void MarkCollaborationPreviewDirty()
    {
        if (isDisposed || currentCollaborationRoom is not { } room || !IsCollaborationPreviewContext(room)) return;
        collaborationPreviewDirty = true;
        ++collaborationPreviewRevision;
        collaborationPreviewDelay?.Cancel();
        CancellationTokenSource delay = CancellationTokenSource.CreateLinkedTokenSource(collaborationPreviewLifetime.Token);
        collaborationPreviewDelay = delay;
        collaborationPreviewTask = UpdateCollaborationPreviewAfterDelayAsync(delay);
    }

    private bool IsCollaborationPreviewContext(CollaborationRoomItem room) =>
        documentSyncSession.LoadedFileId is not { } loadedFile ||
        string.Equals(loadedFile, room.LocalDocumentPath, StringComparison.OrdinalIgnoreCase);

    private async Task UpdateCollaborationPreviewAfterDelayAsync(CancellationTokenSource delay)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(750), delay.Token);
            await CacheCurrentCollaborationPreviewAsync();
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (ReferenceEquals(collaborationPreviewDelay, delay)) collaborationPreviewDelay = null;
            delay.Dispose();
        }
    }

    private async Task CacheCurrentCollaborationPreviewAsync()
    {
        if (isDisposed || !collaborationPreviewDirty) return;
        CancellationToken token = collaborationPreviewLifetime.Token;
        bool entered = false;
        try
        {
            await collaborationPreviewGate.WaitAsync(token);
            entered = true;
            if (isDisposed || !collaborationPreviewDirty || currentCollaborationRoom is not { PreviewDocument: { } cover } room ||
                !IsCollaborationPreviewContext(room) || !ViewModel.IsCanvasReady || canvasHost is null ||
                pendingDocumentLoad is not null || CurrentInsertContext is not { } context)
                return;
            long revision = collaborationPreviewRevision;
            BridgeMessage request = BridgeMessage.Create(BridgeEvents.RequestExport, new { contextId = context, format = "snapshot" });
            TaskCompletionSource<JsonElement> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            exportRequests.Add(request.MessageId, completion);
            JsonElement reply;
            try
            {
                canvasHost.Send(request);
                reply = await completion.Task.WaitAsync(BridgeRequestTimeout, token);
            }
            finally { exportRequests.Remove(request.MessageId); }
            // Keep room identity separate from local-file autosave, including joined rooms without a local file.
            if (isDisposed || !ReferenceEquals(currentCollaborationRoom, room) || CurrentInsertContext != context ||
                reply.GetProperty("contextId").GetString() != context || !ViewModel.CollaborationRooms.Contains(room)) return;
            ExcalidrawDocument snapshot = ExcalidrawDocument.Parse(reply.GetProperty("document").GetRawText());
            await collaborationPreviewStore.SaveAsync(room.RoomId, snapshot, token);
            if (isDisposed) return;
            cover.RefreshAfterSave();
            if (ReferenceEquals(currentCollaborationRoom, room) && revision == collaborationPreviewRevision)
                collaborationPreviewDirty = false;
            QueueMissingFileCovers();
        }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            // Preview failures retain the previous cover and must not prevent leaving or saving a room.
            System.Diagnostics.Debug.WriteLine($"Could not update the collaboration preview: {exception}");
        }
        finally { if (entered) collaborationPreviewGate.Release(); }
    }

    private void DisposeCollaborationPreviews()
    {
        collaborationPreviewDelay?.Cancel();
        collaborationPreviewLifetime.Cancel();
        collaborationPreviewLifetime.Dispose();
    }
}
