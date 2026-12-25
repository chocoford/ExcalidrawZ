using ExcalidrawZ.App.Views;
using ExcalidrawZ.Canvas.Synchronization;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Storage.Documents;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private const int HistoryThumbnailMaxPixelSize = 256;
    private readonly FileHistoryStore fileHistoryStore = new(Path.Combine(AppProfile.DataRoot, "history"));
    private readonly FileHistoryWindow fileHistoryWindow = new();
    private readonly HashSet<Task> historyTasks = [];
    private CancellationTokenSource historyPreviewCancellation = new();
    private string? historyPanelPath;
    private long historyRefreshGeneration;
    private bool isGeneratingHistoryPreviews;
    private bool historyActionRunning;
    private bool fileHistoryCapturePending;
    private Flyout? historyDetailFlyout;

    private bool IsHistoryVisible => isTrailingSidebarOpen && activeTrailingSidebarTab == TrailingSidebarTab.History;

    private void InitializeFileHistory()
    {
        CanvasHistoryPanel.ItemInvoked += (_, item) => ShowFileHistoryDetail(item);
        CanvasHistoryPanel.PreviewsRequested += (_, _) => QueueHistoryPreviews();
    }

    private async void TrackHistoryTask(Task task)
    {
        historyTasks.Add(task);
        try { await task; }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            if (!isDisposed) CanvasHistoryPanel.ShowError(exception.Message);
        }
        finally { historyTasks.Remove(task); }
    }

    private void ResetFileHistorySession()
    {
        fileHistoryWindow.Reset();
        fileHistoryCapturePending = false;
        historyDetailFlyout?.Hide();
        historyPanelPath = null;
        historyRefreshGeneration++;
        historyPreviewCancellation.Cancel();
        historyPreviewCancellation.Dispose();
        historyPreviewCancellation = new();
        if (isDisposed) return;
        CanvasHistoryPanel.SetCheckpoints([], currentDocumentPath is not null, GetEffectiveTheme());
        QueueFileHistoryRefresh();
    }

    private void QueueFileHistoryRefresh()
    {
        if (isDisposed || !IsHistoryVisible || historyPreviewCancellation.IsCancellationRequested) return;
        long generation = ++historyRefreshGeneration;
        TrackHistoryTask(RefreshFileHistoryAsync(currentDocumentPath, generation, historyPreviewCancellation.Token));
    }

    private async Task RefreshFileHistoryAsync(string? path, long generation, CancellationToken token)
    {
        bool newFile = !string.Equals(historyPanelPath, path, StringComparison.OrdinalIgnoreCase);
        if (newFile) CanvasHistoryPanel.SetLoading();
        try
        {
            var checkpoints = path is null ? [] : await fileHistoryStore.LoadAsync(path, token);
            if (isDisposed || token.IsCancellationRequested || generation != historyRefreshGeneration) return;
            historyPanelPath = path;
            CanvasHistoryPanel.SetCheckpoints(checkpoints, path is not null, GetEffectiveTheme());
            QueueHistoryPreviews();
        }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            if (isDisposed || token.IsCancellationRequested || generation != historyRefreshGeneration) return;
            historyPanelPath = path;
            CanvasHistoryPanel.SetCheckpoints([], path is not null, GetEffectiveTheme());
            CanvasHistoryPanel.ShowError(AppText.Format("CouldNotLoadFileHistory_6801df6", exception.Message));
        }
    }

    private void QueueHistoryPreviews()
    {
        if (isDisposed || isGeneratingHistoryPreviews || historyPreviewCancellation.IsCancellationRequested ||
            !IsHistoryVisible || canvasHost is null || !ViewModel.IsCanvasReady ||
            historyPanelPath is null || !string.Equals(historyPanelPath, currentDocumentPath, StringComparison.OrdinalIgnoreCase)) return;
        TrackHistoryTask(GenerateHistoryPreviewsAsync(historyPanelPath, historyPreviewCancellation.Token));
    }

    private async Task GenerateHistoryPreviewsAsync(string path, CancellationToken token)
    {
        isGeneratingHistoryPreviews = true;
        try
        {
            while (!token.IsCancellationRequested && IsHistoryVisible && CanvasHistoryPanel.TakePreview() is { } next)
            {
                var (item, theme) = next;
                try
                {
                    var document = await fileHistoryStore.ReadDocumentAsync(path, item.Checkpoint, token);
                    var preview = await CreateCanvasDocumentPreviewAsync(document.Root, theme, fitToElements: false,
                        decodeWidth: HistoryThumbnailMaxPixelSize, token, thumbnailViewport: true);
                    if (!isDisposed && !token.IsCancellationRequested)
                        CanvasHistoryPanel.SetPreview(item.Checkpoint.ContentId, theme, preview);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception) { /* A failed thumbnail must not prevent opening the checkpoint's content. */ }
            }
        }
        catch (OperationCanceledException) { }
        finally { isGeneratingHistoryPreviews = false; }
        if (!isDisposed && token.IsCancellationRequested) QueueHistoryPreviews();
    }

    private async Task RecordSavedFileHistoryAsync(DocumentSaveTarget target, ExcalidrawDocument before, ExcalidrawDocument after)
    {
        if (isDisposed || !documentSyncSession.CanPersist(target)) return;
        fileHistoryCapturePending |= FileHistoryCheckpoint.HasDrawingChanged(before, after);
        if (!fileHistoryCapturePending) return;
        try
        {
            var checkpoint = await fileHistoryStore.RecordAsync(target.Path, after,
                checkpointToUpdate: fileHistoryWindow.CheckpointToUpdate(DateTimeOffset.UtcNow));
            if (isDisposed || !documentSyncSession.CanPersist(target)) return;
            fileHistoryWindow.Commit(checkpoint);
            fileHistoryCapturePending = false;
            QueueFileHistoryRefresh();
        }
        catch (Exception exception)
        {
            if (!isDisposed)
            {
                CanvasHistoryPanel.ShowError(AppText.Format("DrawingSavedButItsCheckpoint_90b290e", exception.Message));
                ViewModel.StatusText = AppText.Get("DrawingSavedFileHistoryCould_22d63c9");
            }
        }
    }

    private void ShowFileHistoryDetail(FileHistoryItem item)
    {
        if (isDisposed || historyActionRunning || historyPanelPath is null) return;
        var target = documentSyncSession.CaptureSaveTarget(historyPanelPath);
        if (target is null) return;
        historyDetailFlyout?.Hide();
        FileHistoryDetailView detail = new(item, Math.Clamp(RootGrid.ActualWidth - 64, 260, 400), RootGrid.ActualTheme);
        Flyout flyout = new() { Content = detail, Placement = FlyoutPlacementMode.Left };
        Style presenter = new(typeof(FlyoutPresenter));
        presenter.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        presenter.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, 440d));
        flyout.FlyoutPresenterStyle = presenter;
        historyDetailFlyout = flyout;
        CancellationTokenSource previewCancellation = new();
        CancellationToken token = previewCancellation.Token;
        Task previewTask = Task.CompletedTask;
        flyout.Closed += async (_, _) =>
        {
            previewCancellation.Cancel();
            if (ReferenceEquals(historyDetailFlyout, flyout)) historyDetailFlyout = null;
            try { await previewTask; }
            finally { previewCancellation.Dispose(); }
        };
        detail.DeleteRequested += (_, _) => TrackHistoryTask(DeleteFileCheckpointAsync(target, item, detail, flyout));
        detail.RestoreRequested += (_, _) => TrackHistoryTask(RestoreFileCheckpointAsync(target, item, detail, flyout));
        flyout.ShowAt(CanvasHistoryPanel.ContainerFor(item) ?? CanvasHistoryPanel);
        previewTask = LoadFileCheckpointDetailAsync(target.Path, item, detail, token);
        TrackHistoryTask(previewTask);
    }

    private async Task LoadFileCheckpointDetailAsync(string path, FileHistoryItem item, FileHistoryDetailView detail, CancellationToken token)
    {
        try
        {
            var document = await fileHistoryStore.ReadDocumentAsync(path, item.Checkpoint, token);
            token.ThrowIfCancellationRequested();
            if (isDisposed) return;
            detail.ContentReady();
            await detail.ShowPreviewAsync(document, token);
        }
        catch (OperationCanceledException) { }
        catch (Exception exception) { if (!isDisposed && !token.IsCancellationRequested) detail.ShowError(exception.Message); }
    }

    private async Task DeleteFileCheckpointAsync(DocumentSaveTarget target, FileHistoryItem item, FileHistoryDetailView detail, Flyout flyout)
    {
        if (historyActionRunning) return;
        historyActionRunning = true;
        UpdateWindowMenuState();
        detail.SetBusy(true);
        try
        {
            if (isDisposed || !documentSyncSession.CanPersist(target)) throw new InvalidOperationException(AppText.Get("TheActiveDrawingHasChanged_133ac46"));
            await fileHistoryStore.DeleteAsync(target.Path, item.Checkpoint.Id);
            if (isDisposed) return;
            flyout.Hide();
            QueueFileHistoryRefresh();
        }
        catch (Exception exception) { if (!isDisposed) detail.ShowError(exception.Message); }
        finally
        {
            historyActionRunning = false;
            UpdateWindowMenuState();
            if (!isDisposed) detail.SetBusy(false);
        }
    }

    private async Task RestoreFileCheckpointAsync(DocumentSaveTarget target, FileHistoryItem item, FileHistoryDetailView detail, Flyout flyout)
    {
        if (historyActionRunning) return;
        historyActionRunning = true;
        UpdateWindowMenuState();
        detail.SetBusy(true);
        await documentTransitionGate.WaitAsync();
        bool canvasWasInteractive = CanvasWebView.IsHitTestVisible;
        bool toolbarWasInteractive = CanvasToolbarHost.IsHitTestVisible;
        FileOpenTransition? transition = null;
        try
        {
            if (isDisposed || !documentSyncSession.CanPersist(target)) throw new InvalidOperationException(AppText.Get("TheActiveDrawingHasChanged_133ac46"));
            CanvasWebView.IsHitTestVisible = false;
            CanvasToolbarHost.IsHitTestVisible = false;
            CanvasHistoryTabButton.Focus(FocusState.Programmatic);
            // Read the selected immutable version before flushing, which may update a regular checkpoint.
            var restored = await fileHistoryStore.ReadDocumentAsync(target.Path, item.Checkpoint);
            if (!await FlushCurrentDocumentAsync()) throw new IOException(AppText.Get("TheCurrentDrawingCouldNot_ac57290"));
            await documentSaveGate.WaitAsync();
            try
            {
                if (isDisposed || !documentSyncSession.CanPersist(target)) throw new InvalidOperationException(AppText.Get("TheActiveDrawingHasChanged_5c16b71"));
                string expectedVersion = currentDocumentDiskVersion ?? throw new IOException(AppText.Get("TheCurrentDrawingHasNo_69d2e60"));
                var retainedPreview = await CaptureCurrentCanvasPreviewAsync();
                if (isDisposed) throw new OperationCanceledException("The canvas is closed.");
                transition = PrepareFileOpenTransition(target.Path, null, retainedPreview);
                StartFileOpenTransition(transition);
                await ApplyFileCheckpointAsync(target.Path, restored, expectedVersion, activeCanvasSession);
                await CompleteFileOpenTransitionAsync(transition);
                string? checkpointError = null;
                try { await fileHistoryStore.RecordAsync(target.Path, restored, FileCheckpointSource.RestorePost); }
                catch (Exception exception) { checkpointError = exception.Message; }
                if (!isDisposed)
                {
                    QueueFileHistoryRefresh();
                    flyout.Hide();
                    ViewModel.StatusText = checkpointError is null ? AppText.Get("CheckpointRestored_eceb1cc") : AppText.Format("DrawingRestoredItsRestoreCheckpoint_36e7321", checkpointError);
                }
            }
            finally { documentSaveGate.Release(); }
        }
        catch (Exception exception) { if (!isDisposed) { detail.ShowError(exception.Message); CanvasHistoryPanel.ShowError(exception.Message); ViewModel.StatusText = exception.Message; } }
        finally
        {
            if (!isDisposed)
            {
                CancelFileOpenTransition(transition);
                CanvasWebView.IsHitTestVisible = canvasWasInteractive;
                CanvasToolbarHost.IsHitTestVisible = toolbarWasInteractive;
                detail.SetBusy(false);
            }
            historyActionRunning = false;
            UpdateWindowMenuState();
            documentTransitionGate.Release();
        }
    }

    // Callers own the document transition and save gates, along with their confirmation and history labels.
    private async Task ApplyFileCheckpointAsync(string path, ExcalidrawDocument restored, string expectedVersion,
        CanvasSession? session, CancellationToken token = default)
    {
        bool IsCurrentCanvas() => !isDisposed && session is not null && ReferenceEquals(activeCanvasSession, session) &&
            string.Equals(path, session.DocumentPath, StringComparison.OrdinalIgnoreCase);

        async Task ReloadCanvasAsync(ExcalidrawDocument document, string version)
        {
            if (!IsCurrentCanvas()) return;
            await LoadDocumentIntoCanvasAsync(path, document);
            if (!IsCurrentCanvas()) return;
            session!.SetDocumentBaseline(document, version);
            ViewModel.IsDirty = false;
        }

        void RefreshAfterRestore()
        {
            if (isDisposed) return;
            if (IsCurrentCanvas())
            {
                ResetFileHistorySession();
                RefreshCanvasDrawingSettingsFromDocument();
            }
            RefreshDocumentAfterSave(path);
        }

        FileHistoryRestorer restorer = new(fileHistoryStore, documentStore);
        try { await restorer.RestoreAsync(path, restored, expectedVersion, session is null ? null : ReloadCanvasAsync, token); }
        catch (FileHistoryRestoreException exception)
        {
            if (IsCurrentCanvas())
            {
                if (exception.OriginalRestored) RefreshAfterRestore();
                else
                {
                    ResetCurrentDocumentState();
                    ShowPage(MainPage.FileHome);
                }
            }
            throw;
        }
        RefreshAfterRestore();
    }

    private async Task RelocateFileHistoryAsync(string oldPath, string newPath)
    {
        try { await fileHistoryStore.RelocateAsync(oldPath, newPath); }
        catch (Exception exception) { if (!isDisposed) await ShowErrorDialogAsync(AppText.Get("FileMovedHistoryCouldNot_7becf86"), exception.Message); }
    }

    private async Task RemoveFileHistoryAsync(string path)
    {
        try { await fileHistoryStore.RemoveUnderAsync(path); }
        catch (Exception exception) { if (!isDisposed) await ShowErrorDialogAsync(AppText.Get("FileDeletedHistoryCouldNot_709b175"), exception.Message); }
    }

    private async Task DisposeFileHistoryAsync()
    {
        historyDetailFlyout?.Hide();
        try { await Task.WhenAll(historyTasks.ToArray()); }
        catch (Exception) { }
        await documentSaveGate.WaitAsync();
        try { fileHistoryStore.Dispose(); historyPreviewCancellation.Dispose(); }
        finally { documentSaveGate.Release(); }
    }
}
