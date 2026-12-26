using ExcalidrawZ.App.Views;
using ExcalidrawZ.Canvas.Bridge;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Storage.Documents;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private readonly UnlockedContentSession unlockSession = new();
    private LockedContentActivityMonitor? lockedContentMonitor;
    private Grid? lockedContentSurface;
    private TextBlock? lockedContentMessage;
    private Button? lockedContentUnlock;
    private HyperlinkButton? lockedContentRecovery;
    private bool lockedDrawingUnlockRunning;
    private string? securityLockedDocumentPath;
    private string? securityLockedConversationId;
    private Task automaticRelockTask = Task.CompletedTask;
    private bool resumeLockedDrawing, systemSessionLocked;
    private long unlockGeneration;
    private bool IsProtectedDrawing(string path)
    {
        if (documentStore.IsKnownProtected(path)) return true;
        try { return File.Exists(path) && LockedContentEnvelope.IsLocked(File.ReadAllBytes(path)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    private void InitializeLockedContentSession()
    {
        lockedContentSurface = new Grid { Background = (Brush)Application.Current.Resources["SolidBackgroundFillColorBaseBrush"], Visibility = Visibility.Collapsed };
        Views.LockedDrawingUnlockView panel = new();
        lockedContentMessage = panel.Message; lockedContentUnlock = panel.SystemUnlock; lockedContentRecovery = panel.Recovery;
        lockedContentUnlock.Click += async (_, _) =>
        {
            try { await automaticRelockTask; if (securityLockedDocumentPath is { } path) await UnlockCoveredDrawingAsync(path); }
            catch (OperationCanceledException) { }
            catch (Exception error) { lockedContentMessage.Text = error.Message; }
        };
        lockedContentRecovery.Click += async (_, _) =>
        {
            try { await automaticRelockTask; if (securityLockedDocumentPath is { } path) await UnlockCoveredDrawingAsync(path, useRecoveryKey: true); }
            catch (OperationCanceledException) { }
            catch (Exception error) { lockedContentMessage.Text = error.Message; }
        };
        lockedContentSurface.Children.Add(panel);
        Microsoft.UI.Xaml.Controls.Canvas.SetZIndex(lockedContentSurface, 10);
        CanvasWorkspace.Children.Add(lockedContentSurface);
        lockedContentMonitor = new(WinRT.Interop.WindowNative.GetWindowHandle(this), DispatcherQueue);
        lockedContentMonitor.Activity += () => unlockSession.NoteActivity();
        lockedContentMonitor.Tick += () =>
        {
            if (unlockSession.ShouldRelock(unlockSession.RecoveryKey is not null || documentStore.HasUnlockedContent || aiConversations.HasUnlockedContent)) QueueAutomaticRelock(false);
        };
        lockedContentMonitor.SessionChanged += locked =>
        {
            systemSessionLocked = locked;
            if (locked) { unlockGeneration++; QueueAutomaticRelock(true); }
            else _ = ResumeLockedDrawingAsync();
        };
        CanvasAiChatPanel.UnlockRequested += async () =>
        {
            await automaticRelockTask;
            if (securityLockedConversationId is { } id) await RunMenuActionAsync(AppText.Get("UnlockConversation_db11d17"), () => LoadAiConversationAsync(id));
        };
    }

    private void QueueAutomaticRelock(bool allowResume)
    {
        if (isDisposed || !automaticRelockTask.IsCompleted) return;
        if (unlockSession.RecoveryKey is null && !documentStore.HasUnlockedContent && !aiConversations.HasUnlockedContent) return;
        resumeLockedDrawing |= allowResume;
        CoverRevokedSession();
        automaticRelockTask = RelockContentAsync(automatic: true);
    }
    private void CoverRevokedSession()
    {
        StopFileReturnTransition();
        unlockSession.End();
        securityAccessCancellation.Cancel(); securityAccessCancellation.Dispose(); securityAccessCancellation = new();
        securitySettingsPage?.SetManagementUnlocked(false);
        libraryManagementPage?.RevokeProtectedPreview();
        unlockGeneration++;
        documentStore.RevokeReadAccess(); aiConversations.RevokeReadAccess();
        aiProposalPreview?.Close();
        fileCoverGeneration++; historyPreviewCancellation.Cancel();
        historyDetailFlyout?.Hide();
        CanvasHistoryPanel.ClearPreviews();
        if (aiConversation is { } conversation && aiConversations.IsLocked(conversation.Id))
        { securityLockedConversationId = conversation.Id; aiTurn?.Cancel(); CanvasAiChatPanel.SetPrivacyShield(true); }
        CoverLockedFilePreviews();
        if (activeFileOpenTransition is { } opening && IsProtectedDrawing(opening.FileId))
        {
            // A preview and pending scene belong to the revoked session too, even
            // while the old, unprotected drawing is still the current save target.
            SetFileOpenCoverDisplay(null, locked: true);
            if (localCanvasSession.PendingLoad is { } pending)
            {
                CanvasWebViews.Opacity = 0; CanvasWebViews.IsHitTestVisible = false;
                pending.Completion.TrySetException(new LockedDocumentException(opening.FileId));
            }
        }
        // Cover the scene synchronously, before awaiting saves or a busy document transition.
        if (PresentedDrawingPath is { } path && IsProtectedDrawing(path))
        {
            exportCancellation?.Cancel(); exportDialog?.Hide(); cloudConflictCancellation?.Cancel();
            securityLockedDocumentPath = path;
            lockedContentSurface!.Visibility = Visibility.Visible;
            CanvasWebViews.Opacity = 0; CanvasWebViews.IsHitTestVisible = false;
            UpdateTrashDrawingInputGuard();
            ViewModel.IsCanvasReady = false; StopViewerTracking();
            UpdateViewerBinding();
            _ = RefreshLockedDrawingAvailabilityAsync(path);
        }
    }

    private async Task RefreshLockedDrawingAvailabilityAsync(string path)
    {
        try
        {
            var availability = await SystemUnlockAvailabilityAsync();
            if (isDisposed || securityLockedDocumentPath != path) return;
            lockedContentUnlock!.IsEnabled = availability.Available && !lockedDrawingUnlockRunning;
            if (!availability.Available && !lockedDrawingUnlockRunning) lockedContentMessage!.Text = availability.Fallback ?? "Use your Recovery Key to unlock this content.";
        }
        catch (Exception error) { if (!isDisposed && securityLockedDocumentPath == path) lockedContentMessage!.Text = error.Message; }
    }

    private async Task ResumeLockedDrawingAsync()
    {
        await automaticRelockTask;
        if (!resumeLockedDrawing || isDisposed || systemSessionLocked) return;
        resumeLockedDrawing = false;
        if (currentPage != MainPage.Canvas || securityLockedDocumentPath is not { } path) return;
        try { await UnlockCoveredDrawingAsync(path); }
        catch (OperationCanceledException) { }
        catch (Exception error) { lockedContentMessage!.Text = error.Message; }
    }

    private async Task ShowLockedDrawingAsync(string path, string? message, LibraryTrashCard? deletedDrawing)
    {
        if (isDisposed) return;
        ResetCurrentDocumentState();
        activeCanvasSession.DeletedDrawing = deletedDrawing;
        currentDocumentPath = deletedDrawing is null ? path : null;
        securityLockedDocumentPath = path;
        ViewModel.DocumentName = deletedDrawing?.Document.DisplayName ?? Path.GetFileNameWithoutExtension(path);
        ViewModel.IsCanvasReady = false;
        lockedContentSurface!.Visibility = Visibility.Visible; CanvasWebViews.Opacity = 0; CanvasWebViews.IsHitTestVisible = false;
        CanvasToolbar.IsHitTestVisible = false; StopViewerTracking(); UpdateViewerBinding();
        UpdateTrashDrawingInputGuard();
        SelectActiveDocumentNavigationItem(reveal: true);
        var availability = await SystemUnlockAvailabilityAsync();
        if (isDisposed || securityLockedDocumentPath != path) return;
        lockedContentMessage!.Text = message ?? availability.Fallback ?? "Unlock with Windows Hello to continue.";
        lockedContentUnlock!.IsEnabled = availability.Available;
    }

    private async Task UnlockCoveredDrawingAsync(string path, bool useRecoveryKey = false)
    {
        if (lockedDrawingUnlockRunning || isDisposed) return;
        long navigationGeneration = linkedFolderNavigationGeneration;
        long openGeneration = documentOpenRequestGeneration;
        bool IsCurrent() => !isDisposed && currentPage == MainPage.Canvas &&
            navigationGeneration == linkedFolderNavigationGeneration && openGeneration == documentOpenRequestGeneration &&
            string.Equals(path, securityLockedDocumentPath, StringComparison.OrdinalIgnoreCase);
        if (!IsCurrent()) return;
        lockedDrawingUnlockRunning = true; lockedContentUnlock!.IsEnabled = false; lockedContentRecovery!.IsEnabled = false;
        try
        {
            if (IsProtectedDrawing(path) && !documentStore.IsUnlocked(path))
            {
                if (useRecoveryKey)
                {
                    if (!await RequestDrawingUnlockAsync(path, AppText.Get("UnlockToContinueWhereYou_c17a6d7"), useRecoveryKey: true)) return;
                }
                else
                {
                    var unlock = await TryUnlockDrawingAutomaticallyAsync(path);
                    if (!unlock.Unlocked || !IsCurrent())
                    {
                        if (IsCurrent()) lockedContentMessage!.Text = unlock.Message ?? "Unlock with Windows Hello to continue.";
                        return;
                    }
                }
            }
            if (IsCurrent()) await OpenDocumentAsync(path, forceReload: true, deletedDrawing: CurrentDeletedDrawing);
        }
        finally
        {
            lockedDrawingUnlockRunning = false;
            if (!isDisposed)
            {
                lockedContentRecovery!.IsEnabled = true;
                var availability = await SystemUnlockAvailabilityAsync();
                if (securityLockedDocumentPath == path) lockedContentUnlock!.IsEnabled = availability.Available;
            }
        }
    }

    private void CompleteSecurityOpen()
    {
        securityLockedDocumentPath = null; resumeLockedDrawing = false;
        if (lockedContentSurface is not null) lockedContentSurface.Visibility = Visibility.Collapsed;
        CanvasWebViews.Opacity = 1; CanvasWebViews.IsHitTestVisible = true;
        UpdateTrashDrawingInputGuard();
        if (activeCanvasSession is { IsReady: true, IsFaulted: false }) ViewModel.IsCanvasReady = true;
        unlockSession.NoteActivity();
    }

    private async Task RelockContentAsync(bool automatic)
    {
        try
        {
            if (!automatic || securityLockedConversationId is not null) { aiTurn?.Cancel(); await aiRunning; }
            await documentTransitionGate.WaitAsync();
            try
            {
                if ((!automatic || PresentedDrawingPath is { } currentPath && IsProtectedDrawing(currentPath)) &&
                    (!await FlushCurrentDocumentAsync() || !await FlushPresentationSettingsAsync()))
                    throw new IOException(AppText.Get("ChangesCouldNotBeSaved_83d0bab"));
                CanvasSession local = localCanvasSession;
                if (local.PresentedPath is { } path && IsProtectedDrawing(path))
                {
                    bool selected = ReferenceEquals(activeCanvasSession, local);
                    local.ResetDocumentSync();
                    local.Host.Send(BridgeMessage.Create(BridgeEvents.OpenDocument, new { document = ExcalidrawDocument.CreateEmpty().Root, fileName = "", fileId = Guid.NewGuid().ToString() }));
                    if (selected)
                    {
                        securityLockedDocumentPath = path;
                        lockedContentSurface!.Visibility = Visibility.Visible;
                        CanvasWebViews.Opacity = 0; CanvasWebViews.IsHitTestVisible = false;
                        ViewModel.IsDirty = false; ViewModel.IsCanvasReady = false;
                        UpdateTrashDrawingInputGuard();
                        StopViewerTracking();
                    }
                    else local.DocumentPath = null;
                }
                documentStore.RelockAll(); aiConversations.RelockAll(); unlockSession.End();
                fileCoverGeneration++; ResetFileHistorySession(); ResetPresentationSession();
                editedPresentationConfigurations.Clear();
                if (securityLockedConversationId is { } conversationId)
                { NewAiConversation(); securityLockedConversationId = conversationId; CanvasAiChatPanel.SetPrivacyShield(true); }
                CoverLockedFilePreviews();
                QueueMissingFileCovers(resetForTheme: true);
                if (lockedContentMessage is not null) lockedContentMessage.Text = AppText.Get("UnlockToContinueWhereYou_c17a6d7");
                if (!automatic) resumeLockedDrawing = false;
                UpdateViewerBinding();
            }
            finally { documentTransitionGate.Release(); }
        }
        catch (Exception error)
        {
            if (isDisposed) return;
            if (lockedContentMessage is not null) lockedContentMessage.Text = error.Message;
            ViewModel.StatusText = error.Message;
            if (!automatic) throw;
        }
    }
}
