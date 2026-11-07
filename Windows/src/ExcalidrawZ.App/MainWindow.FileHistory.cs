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
    private readonly FileHistoryStore fileHistoryStore = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ExcalidrawZ", "history"));
    private readonly FileHistoryWindow fileHistoryWindow = new();
    private readonly HashSet<Task> historyTasks = [];
    private CancellationTokenSource historyPreviewCancellation = new();
    private string? historyPanelPath;
    private long historyRefreshGeneration;
    private bool isGeneratingHistoryPreviews;
    private bool historyActionRunning;
    private bool fileHistoryCapturePending;
    private bool historyPreviewsNeedReset;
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
        CanvasHistoryPanel.SetCheckpoints([], currentDocumentPath is not null, resetPreviews: true);
        QueueFileHistoryRefresh();
    }

    private void QueueFileHistoryRefresh(bool resetPreviews = false)
    {
        historyPreviewsNeedReset |= resetPreviews;
        if (isDisposed || !IsHistoryVisible) return;
        long generation = ++historyRefreshGeneration;
        historyPreviewCancellation.Cancel();
        historyPreviewCancellation.Dispose();
        historyPreviewCancellation = new();
        TrackHistoryTask(RefreshFileHistoryAsync(currentDocumentPath, generation, historyPreviewsNeedReset, historyPreviewCancellation.Token));
    }

    private async Task RefreshFileHistoryAsync(string? path, long generation, bool resetPreviews, CancellationToken token)
    {
        bool newFile = !string.Equals(historyPanelPath, path, StringComparison.OrdinalIgnoreCase);
        if (newFile) CanvasHistoryPanel.SetLoading();
        try
        {
            var checkpoints = path is null ? [] : await fileHistoryStore.LoadAsync(path, token);
            if (isDisposed || token.IsCancellationRequested || generation != historyRefreshGeneration) return;
            historyPanelPath = path;
            CanvasHistoryPanel.SetCheckpoints(checkpoints, path is not null, resetPreviews || newFile);
            historyPreviewsNeedReset = false;
            QueueHistoryPreviews();
        }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            if (isDisposed || generation != historyRefreshGeneration) return;
            historyPanelPath = path;
            CanvasHistoryPanel.SetCheckpoints([], path is not null);
            CanvasHistoryPanel.ShowError($"Could not load file history: {exception.Message}");
        }
    }

    private void QueueHistoryPreviews()
    {
        if (isDisposed || isGeneratingHistoryPreviews || !IsHistoryVisible || canvasHost is null || !ViewModel.IsCanvasReady ||
            historyPanelPath is null || !string.Equals(historyPanelPath, currentDocumentPath, StringComparison.OrdinalIgnoreCase)) return;
        TrackHistoryTask(GenerateHistoryPreviewsAsync(historyPanelPath, historyPreviewCancellation.Token));
    }

    private async Task GenerateHistoryPreviewsAsync(string path, CancellationToken token)
    {
        isGeneratingHistoryPreviews = true;
        try
        {
            while (IsHistoryVisible && CanvasHistoryPanel.TakePreview() is { } item)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var document = await fileHistoryStore.ReadDocumentAsync(path, item.Checkpoint, token);
                    var preview = await CreateCanvasDocumentPreviewAsync(document.Root, GetEffectiveTheme(), fitToElements: false, decodeWidth: 720, token);
                    if (!isDisposed && !token.IsCancellationRequested) item.Preview = preview;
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
                CanvasHistoryPanel.ShowError($"Drawing saved, but its checkpoint could not be saved: {exception.Message}");
                ViewModel.StatusText = "Drawing saved; file history could not be updated";
            }
        }
    }

    private void ShowFileHistoryDetail(FileHistoryItem item)
    {
        if (isDisposed || historyActionRunning || historyPanelPath is null) return;
        var target = documentSyncSession.CaptureSaveTarget(historyPanelPath);
        if (target is null) return;
        historyDetailFlyout?.Hide();
        FileHistoryDetailView detail = new(item, Math.Clamp(RootGrid.ActualWidth - 64, 260, 400));
        Flyout flyout = new() { Content = detail, Placement = FlyoutPlacementMode.Left };
        Style presenter = new(typeof(FlyoutPresenter));
        presenter.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        presenter.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, 440d));
        flyout.FlyoutPresenterStyle = presenter;
        historyDetailFlyout = flyout;
        CancellationTokenSource previewCancellation = new();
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
        previewTask = LoadFileCheckpointDetailAsync(target.Path, item, detail, previewCancellation);
        TrackHistoryTask(previewTask);
    }

    private async Task LoadFileCheckpointDetailAsync(string path, FileHistoryItem item, FileHistoryDetailView detail, CancellationTokenSource cancellation)
    {
        try
        {
            var document = await fileHistoryStore.ReadDocumentAsync(path, item.Checkpoint, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (isDisposed) return;
            detail.ContentReady();
            if (item.Checkpoint.ElementCount == 0) { detail.PreviewFinished(); return; }
            var preview = await CreateCanvasDocumentPreviewAsync(document.Root, GetEffectiveTheme(), true, 1200, cancellation.Token);
            if (!isDisposed && !cancellation.IsCancellationRequested) detail.SetPreview(preview);
        }
        catch (OperationCanceledException) { }
        catch (Exception exception) { if (!isDisposed && !cancellation.IsCancellationRequested) detail.ShowError(exception.Message); }
        finally { if (!isDisposed) detail.PreviewFinished(); }
    }

    private async Task DeleteFileCheckpointAsync(DocumentSaveTarget target, FileHistoryItem item, FileHistoryDetailView detail, Flyout flyout)
    {
        if (historyActionRunning) return;
        historyActionRunning = true;
        UpdateWindowMenuState();
        detail.SetBusy(true);
        try
        {
            if (isDisposed || !documentSyncSession.CanPersist(target)) throw new InvalidOperationException("The active drawing has changed. Reopen its history.");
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
            if (isDisposed || !documentSyncSession.CanPersist(target)) throw new InvalidOperationException("The active drawing has changed. Reopen its history.");
            CanvasWebView.IsHitTestVisible = false;
            CanvasToolbarHost.IsHitTestVisible = false;
            CanvasHistoryTabButton.Focus(FocusState.Programmatic);
            // Read the selected immutable version before flushing, which may update a regular checkpoint.
            var restored = await fileHistoryStore.ReadDocumentAsync(target.Path, item.Checkpoint);
            if (!await FlushCurrentDocumentAsync("restoreCheckpoint")) throw new IOException("The current drawing could not be saved. Nothing was restored.");
            await documentSaveGate.WaitAsync();
            try
            {
                if (isDisposed || !documentSyncSession.CanPersist(target)) throw new InvalidOperationException("The active drawing has changed.");
                string expectedVersion = currentDocumentDiskVersion ?? throw new IOException("The current drawing has no disk version.");
                var retainedPreview = await CaptureCurrentCanvasPreviewAsync();
                if (isDisposed) throw new OperationCanceledException("The canvas is closed.");
                transition = PrepareFileOpenTransition(target.Path, null, retainedPreview);
                StartFileOpenTransition(transition);
                try
                {
                    FileHistoryRestorer restorer = new(fileHistoryStore, documentStore);
                    await restorer.RestoreAsync(target.Path, restored, expectedVersion, async (document, version) =>
                    {
                        await LoadDocumentIntoCanvasAsync(target.Path, document);
                        currentDocumentBase = document;
                        currentDocumentDiskVersion = version;
                        ViewModel.IsDirty = false;
                    });
                }
                catch (FileHistoryRestoreException exception)
                {
                    if (!exception.OriginalRestored)
                    {
                        ResetCurrentDocumentState();
                        if (!isDisposed) ShowPage(MainPage.FileHome);
                    }
                    else
                    {
                        ResetFileHistorySession();
                        if (!isDisposed) { RefreshCanvasDrawingSettingsFromDocument(); RefreshDocumentAfterSave(target.Path); }
                    }
                    throw;
                }
                ResetFileHistorySession();
                RefreshCanvasDrawingSettingsFromDocument();
                RefreshDocumentAfterSave(target.Path);
                await CompleteFileOpenTransitionAsync(transition);
                string? checkpointError = null;
                try { await fileHistoryStore.RecordAsync(target.Path, restored, FileCheckpointSource.RestorePost); }
                catch (Exception exception) { checkpointError = exception.Message; }
                if (!isDisposed)
                {
                    QueueFileHistoryRefresh();
                    flyout.Hide();
                    ViewModel.StatusText = checkpointError is null ? "Checkpoint restored" : $"Drawing restored; its restore checkpoint could not be saved: {checkpointError}";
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

    private async Task RelocateFileHistoryAsync(string oldPath, string newPath)
    {
        try { await fileHistoryStore.RelocateAsync(oldPath, newPath); }
        catch (Exception exception) { if (!isDisposed) await ShowErrorDialogAsync("File moved; history could not be moved", exception.Message); }
    }

    private async Task RemoveFileHistoryAsync(string path)
    {
        try { await fileHistoryStore.RemoveUnderAsync(path); }
        catch (Exception exception) { if (!isDisposed) await ShowErrorDialogAsync("File deleted; history could not be removed", exception.Message); }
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
