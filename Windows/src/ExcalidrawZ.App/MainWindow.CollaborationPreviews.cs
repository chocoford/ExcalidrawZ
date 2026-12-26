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
    private bool HasPendingCollaborationPreview => collaborationSessions.Values.Any(
        session => session.PreviewDirty || session.PreviewTask is { IsCompleted: false });

    private void InitializeCollaborationPreview(CollaborationRoomItem room) =>
        room.PreviewDocument ??= SidebarDocumentItem.FromPath(collaborationPreviewStore.GetPath(room.RoomId),
            room.RoleText, room.UpdatedAt.UtcDateTime, room.Name);

    private IEnumerable<SidebarDocumentItem> CoverDocuments => ViewModel.RecentDocuments.Concat(
        ViewModel.CollaborationRooms.Select(room => room.PreviewDocument).OfType<SidebarDocumentItem>()).Concat(trashPage.CoverDocuments);

    private string GetCoverSourcePath(SidebarDocumentItem document)
    {
        if (File.Exists(document.Path)) return document.Path;
        // Existing owned rooms can generate their first cover from their saved local scene.
        return ViewModel.CollaborationRooms.FirstOrDefault(room => ReferenceEquals(room.PreviewDocument, document))
            ?.LocalDocumentPath ?? document.Path;
    }

    private void MarkCollaborationPreviewDirty() => MarkCollaborationPreviewDirty(activeCanvasSession);

    private void MarkCollaborationPreviewDirty(CanvasSession session)
    {
        if (isDisposed || session.Room is null || session.IsFaulted || !IsRetainedRoomSession(session)) return;
        session.PreviewDirty = true;
        ++session.PreviewRevision;
        session.PreviewDelay?.Cancel();
        CancellationTokenSource delay = CancellationTokenSource.CreateLinkedTokenSource(collaborationPreviewLifetime.Token);
        session.PreviewDelay = delay;
        session.PreviewTask = UpdateCollaborationPreviewAfterDelayAsync(session, delay);
    }

    private bool IsRetainedRoomSession(CanvasSession session) =>
        session.Room is { } room && collaborationSessions.GetValueOrDefault(room.RoomId) == session;

    private async Task UpdateCollaborationPreviewAfterDelayAsync(CanvasSession session, CancellationTokenSource delay)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(750), delay.Token);
            if (session.Sync.IsDirty) await SaveCanvasDocumentAsync(session);
            await CacheCollaborationPreviewAsync(session);
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (ReferenceEquals(session.PreviewDelay, delay)) session.PreviewDelay = null;
            delay.Dispose();
        }
    }

    private Task CacheCurrentCollaborationPreviewAsync() => CacheCollaborationPreviewAsync(activeCanvasSession);

    private async Task CacheCollaborationPreviewAsync(CanvasSession session)
    {
        if (isDisposed || !session.PreviewDirty || session.IsFaulted || !IsRetainedRoomSession(session)) return;
        CancellationToken token = collaborationPreviewLifetime.Token;
        bool entered = false;
        try
        {
            await collaborationPreviewGate.WaitAsync(token);
            entered = true;
            if (isDisposed || !session.PreviewDirty || !IsRetainedRoomSession(session) || session.IsFaulted ||
                session.Room is not { PreviewDocument: { } cover } room || !session.IsReady || session.PendingLoad is not null)
                return;
            string context = session.Sync.LoadedFileId ?? $"room:{room.RoomId}";
            long revision = session.PreviewRevision;
            BridgeMessage request = BridgeMessage.Create(BridgeEvents.RequestExport, new { contextId = context, format = "snapshot" });
            JsonElement reply = await session.Host.Client.RequestAsync(request, BridgeEvents.DocumentExport, BridgeRequestTimeout, token);
            if (isDisposed || !IsRetainedRoomSession(session) ||
                reply.GetProperty("contextId").GetString() != context || !ViewModel.CollaborationRooms.Contains(room)) return;
            ExcalidrawDocument snapshot = ExcalidrawDocument.Parse(reply.GetProperty("document").GetRawText());
            session.PreviewDiskVersion = await collaborationPreviewStore.SaveAsync(room.RoomId, snapshot, token);
            if (isDisposed || !IsRetainedRoomSession(session)) return;
            cover.RefreshAfterSave();
            if (revision == session.PreviewRevision) session.PreviewDirty = false;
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

    private async Task<bool> FlushCanvasSessionsAsync()
    {
        if (!await FlushCurrentDocumentAsync(recoverMissing: true, allowDiscard: true)) return false;
        foreach (CanvasSession session in CanvasSessions.ToArray())
        {
            session.PreviewDelay?.Cancel();
            if (session is { Room: not null, IsFaulted: true } || ReferenceEquals(session, activeCanvasSession)) continue;
            if (!await SaveCanvasDocumentAsync(session)) return false;
            await CacheCollaborationPreviewAsync(session);
        }
        return true;
    }

    private void DisposeCollaborationPreviews()
    {
        foreach (CanvasSession session in collaborationSessions.Values) session.PreviewDelay?.Cancel();
        collaborationPreviewLifetime.Cancel();
        collaborationPreviewLifetime.Dispose();
    }
}
