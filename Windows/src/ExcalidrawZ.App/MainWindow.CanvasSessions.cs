using ExcalidrawZ.App.ViewModels;
using ExcalidrawZ.App.Views;
using ExcalidrawZ.Canvas.Bridge;
using ExcalidrawZ.Canvas.Hosting;
using ExcalidrawZ.Canvas.Synchronization;
using ExcalidrawZ.Domain.Documents;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    // A surface owns its bridge and native save identity for its entire lifetime.
    // Hiding it must not navigate, reset the scene, or disconnect its room.
    private sealed class CanvasSession(WebView2 view, WebViewCanvasHost host, CollaborationRoomItem? room = null)
    {
        public WebView2 View { get; } = view;
        public WebViewCanvasHost Host { get; } = host;
        public CollaborationRoomItem? Room { get; } = room;
        public DocumentSyncSession Sync { get; } = new();
        public string? DocumentPath { get; set; }
        public LibraryTrashCard? DeletedDrawing { get; set; }
        public string? PresentedPath => DeletedDrawing?.Document.Path ?? DocumentPath;
        public ExcalidrawDocument? DocumentBase { get; private set; }
        public string? DiskVersion { get; private set; }
        public string? DocumentProtectionId { get; set; }
        public string? MissingSavePath { get; set; }
        public PendingDocumentLoad? PendingLoad { get; set; }
        public PendingDocumentSnapshot? PendingSnapshot { get; set; }
        public PendingAppStateSave? LatestAppStateSave { get; set; }
        public bool IsReady { get; set; }
        public bool SupportsFreehandAutoClose { get; set; }
        public bool IsFaulted { get; set; }
        public string Tool { get; set; } = "selection";
        public bool ToolLocked { get; set; }
        public JsonObject DrawingSettings { get; set; } = new();
        public bool CustomizeDrawingSettings { get; set; }
        public bool PreviewDirty { get; set; }
        public long PreviewRevision { get; set; }
        public string? PreviewDiskVersion { get; set; }
        public CancellationTokenSource? PreviewDelay { get; set; }
        public Task? PreviewTask { get; set; }

        public void SetDocumentBaseline(ExcalidrawDocument? document, string? version)
        {
            DocumentBase = document;
            DiskVersion = version;
            MissingSavePath = null;
        }

        public void ResetDocumentSync()
        {
            PendingLoad?.Completion.TrySetCanceled();
            PendingLoad = null;
            PendingSnapshot?.Completion.TrySetCanceled();
            PendingSnapshot = null;
            LatestAppStateSave = null;
            Sync.Reset();
            SetDocumentBaseline(null, null);
        }
    }

    private CanvasSession localCanvasSession = null!;
    private CanvasSession activeCanvasSession = null!;
    private readonly Dictionary<string, CanvasSession> collaborationSessions = new(StringComparer.Ordinal);
    private WebViewCanvasHost? canvasHost => activeCanvasSession?.Host;
    private WebView2 CanvasWebView => activeCanvasSession?.View ?? LocalCanvasWebView;
    private CollaborationRoomItem? currentCollaborationRoom => activeCanvasSession?.Room;
    private IEnumerable<CanvasSession> CanvasSessions => collaborationSessions.Values.Prepend(localCanvasSession);

    private CanvasSession CreateCanvasSession(WebView2 view, CollaborationRoomItem? room = null)
    {
        WebViewCanvasHost host = new(view, () => CanvasEndpointConfiguration.Load(
            Path.Combine(AppContext.BaseDirectory, "Config", "Secrets.json")).RequireCollaborationPage(), AppProfile.WebViewDataPath);
        CanvasSession session = new(view, host, room) { DrawingSettings = CreateGlobalDrawingSettings() };
        host.MessageReceived += CanvasHost_MessageReceived;
        host.MessageRejected += (_, reason) =>
        {
            if (ReferenceEquals(activeCanvasSession, session)) ViewModel.StatusText = reason;
        };
        host.ExternalNavigationBlocked += (_, uri) =>
        {
            if (ReferenceEquals(activeCanvasSession, session)) ViewModel.StatusText = AppText.Format("BlockedExternalNavigation_4fde1dc", uri.Host);
        };
        host.ProcessFailed += (_, _) =>
        {
            session.IsFaulted = true;
            session.IsReady = false;
            if (!isDisposed && room is not null && IsRetainedRoomSession(session))
                room.Status = CollaborationRoomStatus.Failed;
            session.PendingLoad?.Completion.TrySetException(new IOException(AppText.Get("TheCanvasProcessStopped_14fa010")));
            session.PendingSnapshot?.Completion.TrySetException(new IOException(AppText.Get("TheCanvasProcessStopped_14fa010")));
            if (!ReferenceEquals(activeCanvasSession, session)) return;
            ViewModel.IsCanvasReady = false;
            if (room is not null)
            {
                HideCollaborationLoading();
                ShowPage(MainPage.Collaboration);
                CollaborationStatusBar.Title = AppText.Get("RoomDisconnected_303f65e");
                CollaborationStatusBar.Message = AppText.Get("OpenTheRoomAgainTo_81be859");
                CollaborationStatusBar.Severity = InfoBarSeverity.Error;
                CollaborationStatusBar.IsOpen = true;
            }
        };
        return session;
    }

    private CanvasSession? FindCanvasSession(object? host) =>
        CanvasSessions.FirstOrDefault(session => ReferenceEquals(session.Host, host));

    private void ActivateCanvasSession(CanvasSession session)
    {
        if (!ReferenceEquals(activeCanvasSession, session))
        {
            StopViewerTracking();
            CancelScheduledAutosave();
            CancelScheduledAppStateAutosave();
            InvalidateCurrentDocumentCoverIfNeeded();
            CancelActiveFileCover();
            activeCanvasSession = session;
            UpdateCloudEditorPath();
            ResetFileHistorySession();
            ResetPresentationSession();
        }

        foreach (CanvasSession surface in CanvasSessions)
        {
            bool active = ReferenceEquals(surface, session);
            // Keep the WebView mounted (and the room connected) while it is hidden.
            surface.View.Opacity = active ? 1 : 0;
            surface.View.IsHitTestVisible = active && session.DeletedDrawing is null && session.IsReady &&
                !IsCollaborationLoading && activeFileOpenTransition is null;
            surface.View.IsTabStop = active && session.DeletedDrawing is null;
            Microsoft.UI.Xaml.Controls.Canvas.SetZIndex(surface.View, active ? 1 : 0);
        }
        ViewModel.IsCanvasReady = session.IsReady && !session.IsFaulted;
        ViewModel.IsDirty = session.Sync.IsDirty;
        ViewModel.DocumentName = session.Room?.Name ??
            session.DeletedDrawing?.Document.DisplayName ??
            (session.DocumentPath is { } path ? Path.GetFileNameWithoutExtension(path) : AppText.Get("NoDocument"));
        SetActiveToolbarTool(session.Tool);
        ToolLockButton.IsChecked = session.ToolLocked;
        ToolLockIcon.Glyph = session.ToolLocked ? "\uE72E" : "\uE785";
        ApplyToolbarToggleVisual(ToolLockButton, session.ToolLocked);
        if (ViewModel.IsCanvasReady)
        {
            SyncCanvasTheme();
            ApplyCanvasDrawingSettingsPresentation();
            RefreshTrailingSidebarForLoadedDocument();
            RequestCanvasPreferences();
            if (session.Sync.IsDirty) ScheduleDocumentAutosave();
        }
    }

    private void DisposeCanvasSession(CanvasSession session)
    {
        session.PreviewDelay?.Cancel();
        session.ResetDocumentSync();
        session.Host.MessageReceived -= CanvasHost_MessageReceived;
        session.Host.Dispose();
        session.View.Close();
        if (!ReferenceEquals(session, localCanvasSession)) CanvasWebViews.Children.Remove(session.View);
    }
}
