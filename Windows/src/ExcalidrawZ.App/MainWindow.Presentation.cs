using System.Text.Json;
using ExcalidrawZ.App.Views;
using ExcalidrawZ.Canvas.Bridge;
using ExcalidrawZ.Domain.Presentation;
using ExcalidrawZ.Storage.Presentation;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private readonly PresentationConfigurationStore presentationStore = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ExcalidrawZ", "presentation", "configurations.json"));
    private readonly Dictionary<string, TaskCompletionSource<JsonElement>> presentationRequests = [];
    private readonly Dictionary<string, PresentationConfiguration> editedPresentationConfigurations = [];
    private readonly Dictionary<string, PresentationConfiguration> pendingPresentationConfigurations = [];
    private readonly HashSet<Task> presentationTasks = [];
    private readonly HashSet<Task> presentationSaveTasks = [];
    private CancellationTokenSource presentationCancellation = new();
    private DispatcherTimer? presentationRefreshTimer;
    private long presentationGeneration;
    private string? presentationPanelContext;
    private string? presentationPanelKey;
    private bool presentationReady;
    private string? presentationBackground;
    private PresentationWindow? presentationWindow;
    private bool IsPresentationVisible => currentPage == MainPage.Canvas && isTrailingSidebarOpen && activeTrailingSidebarTab == TrailingSidebarTab.Presentation;
    private string? PresentationStorageKey => currentDocumentPath is { } path ? PresentationConfigurationStore.FileKey(path)
        : currentCollaborationRoom is { } room ? PresentationConfigurationStore.RoomKey(room.RoomId) : null;

    private void InitializePresentation()
    {
        CanvasPresentationPanel.ConfigurationChanged += (_, configuration) =>
        {
            if (isDisposed || presentationPanelKey is not { } key) return;
            editedPresentationConfigurations[key] = configuration;
            TrackPresentationTask(SavePresentationAsync(key, configuration), isSave: true);
            UpdatePresentationHeader();
        };
        CanvasPresentationPanel.RefreshRequested += (_, _) => QueuePresentationRefresh();
    }
    private async Task SavePresentationAsync(string key, PresentationConfiguration configuration)
    {
        pendingPresentationConfigurations[key] = configuration;
        try
        {
            await presentationStore.SaveAsync(key, configuration);
            if (ReferenceEquals(pendingPresentationConfigurations.GetValueOrDefault(key), configuration)) pendingPresentationConfigurations.Remove(key);
        }
        catch (Exception exception) { if (!isDisposed && presentationPanelKey == key) CanvasPresentationPanel.ShowError($"Could not save presentation settings: {exception.Message}"); }
    }
    private async Task<bool> FlushPresentationSettingsAsync()
    {
        bool enabled = CanvasPresentationPanel.IsEnabled;
        CanvasPresentationPanel.IsEnabled = false;
        try
        {
            await Task.WhenAll(presentationSaveTasks.ToArray());
            foreach (var (key, configuration) in pendingPresentationConfigurations.ToArray()) await SavePresentationAsync(key, configuration);
        }
        finally { CanvasPresentationPanel.IsEnabled = enabled; }
        if (pendingPresentationConfigurations.Count == 0) return true;
        await ShowErrorDialogAsync("Could not save presentation settings", "Presentation settings have not been saved. Please retry before continuing.");
        return false;
    }
    private async void TrackPresentationTask(Task task, bool isSave = false)
    {
        presentationTasks.Add(task);
        if (isSave) presentationSaveTasks.Add(task);
        try { await task; }
        catch (OperationCanceledException) { }
        catch (Exception exception) { if (!isDisposed) CanvasPresentationPanel.ShowError(exception.Message); }
        finally { presentationTasks.Remove(task); presentationSaveTasks.Remove(task); }
    }
    private void UpdatePresentationHeader()
    {
        var visible = CanvasPresentationPanel.Slides.Where(item => !item.Page.IsHidden).ToArray();
        PresentationStartHeaderButton.IsEnabled = !isDisposed && pendingDocumentLoad is null && presentationReady &&
            presentationPanelContext == CurrentInsertContext && visible.Length > 0 && visible.All(item => item.Preview is not null && item.PreviewKey == item.Theme + item.Frame.RenderKey);
    }
    private void InvalidatePresentation(bool delayed = false)
    {
        presentationReady = false;
        presentationGeneration++;
        presentationCancellation.Cancel();
        presentationRefreshTimer?.Stop();
        UpdatePresentationHeader();
        if (!IsPresentationVisible || isDisposed) return;
        if (!delayed) { QueuePresentationRefresh(); return; }
        presentationRefreshTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        presentationRefreshTimer.Tick -= PresentationRefreshTimer_Tick;
        presentationRefreshTimer.Tick += PresentationRefreshTimer_Tick;
        presentationRefreshTimer.Start();
    }
    private void HandlePresentationCanvasChange(BridgeMessage message)
    {
        if (message.Payload.TryGetProperty("fileId", out var file) && file.ValueKind == JsonValueKind.String && file.GetString() != CurrentInsertContext) return;
        bool backgroundChanged = false;
        if (message.Payload.TryGetProperty("appState", out var state) && state.ValueKind == JsonValueKind.Object &&
            state.TryGetProperty("viewBackgroundColor", out var color) && color.ValueKind == JsonValueKind.String)
        {
            string? value = color.GetString(); backgroundChanged = value != presentationBackground; presentationBackground = value;
        }
        if (ReadOptionalBoolean(message.Payload, "contentDirty") != false || backgroundChanged) InvalidatePresentation(delayed: true);
    }
    private void PresentationRefreshTimer_Tick(object? sender, object args) { presentationRefreshTimer?.Stop(); QueuePresentationRefresh(); }
    private void QueuePresentationRefresh()
    {
        if (isDisposed || !IsPresentationVisible) return;
        presentationRefreshTimer?.Stop();
        presentationReady = false; UpdatePresentationHeader();
        presentationCancellation.Cancel(); presentationCancellation.Dispose(); presentationCancellation = new();
        long generation = ++presentationGeneration;
        if (!ViewModel.IsCanvasReady || canvasHost is null || pendingDocumentLoad is not null || CurrentInsertContext is not { } context || PresentationStorageKey is not { } key)
        {
            CanvasPresentationPanel.Clear(CurrentInsertContext is not null); return;
        }
        bool changed = presentationPanelContext != context;
        presentationPanelContext = context; presentationPanelKey = key;
        CanvasPresentationPanel.SetLoading(changed);
        TrackPresentationTask(LoadPresentationAsync(context, key, generation, presentationCancellation.Token));
    }
    private async Task<JsonElement> RequestPresentationAsync(string eventName, object payload, CancellationToken token)
    {
        if (canvasHost is null || isDisposed) throw new OperationCanceledException();
        var message = BridgeMessage.Create(eventName, payload);
        TaskCompletionSource<JsonElement> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        presentationRequests.Add(message.MessageId, completion);
        try { canvasHost.Send(message); return await completion.Task.WaitAsync(TimeSpan.FromSeconds(30), token); }
        finally { presentationRequests.Remove(message.MessageId); }
    }
    private bool HandlePresentationReply(BridgeMessage message)
    {
        if (message.CorrelationId is not { } id || !presentationRequests.TryGetValue(id, out var completion)) return false;
        if (message.EventName == BridgeEvents.BridgeError) completion.TrySetException(new InvalidOperationException(message.Payload.GetProperty("message").GetString()));
        else if (message.EventName is BridgeEvents.PresentationFrames or BridgeEvents.DocumentPreview) completion.TrySetResult(message.Payload);
        else return false;
        return true;
    }
    private async Task LoadPresentationAsync(string context, string key, long generation, CancellationToken token)
    {
        bool IsCurrent() => !isDisposed && !token.IsCancellationRequested && generation == presentationGeneration && context == CurrentInsertContext && pendingDocumentLoad is null;
        try
        {
            string theme = GetEffectiveTheme();
            PresentationConfiguration configuration = editedPresentationConfigurations.GetValueOrDefault(key) ?? await presentationStore.LoadAsync(key, token);
            JsonElement reply = await RequestPresentationAsync(BridgeEvents.RequestPresentationFrames, new { contextId = context }, token);
            if (!IsCurrent()) return;
            if (reply.GetProperty("contextId").GetString() != context) throw new InvalidDataException("The presentation response belongs to another drawing.");
            presentationBackground = reply.TryGetProperty("background", out var background) ? background.GetString() : null;
            var frames = reply.GetProperty("frames").EnumerateArray().Select(frame => new PresentationFrame(
                frame.GetProperty("id").GetString()!, frame.GetProperty("title").GetString()!, frame.GetProperty("renderKey").GetString()!)).ToArray();
            configuration = (editedPresentationConfigurations.GetValueOrDefault(key) ?? configuration).Reconcile(frames.Select(frame => frame.Id));
            CanvasPresentationPanel.SetSlides(frames, configuration, theme);
            foreach (var item in CanvasPresentationPanel.Slides.ToArray())
            {
                if (!IsCurrent()) return;
                string renderKey = item.Frame.RenderKey;
                if (item.PreviewKey == theme + renderKey && item.Preview is not null) continue;
                var preview = await RequestPresentationAsync(BridgeEvents.RequestPresentationPreview, new { contextId = context, frameId = item.Page.FrameId, renderKey, theme }, token);
                if (!IsCurrent()) return;
                if (preview.GetProperty("contextId").GetString() != context || preview.GetProperty("frameId").GetString() != item.Page.FrameId || preview.GetProperty("renderKey").GetString() != renderKey)
                    throw new InvalidDataException("The slide preview does not match the requested frame.");
                byte[] bytes = Convert.FromBase64String(preview.GetProperty("blobData").GetString()!);
                using InMemoryRandomAccessStream stream = new();
                using (DataWriter writer = new(stream.GetOutputStreamAt(0))) { writer.WriteBytes(bytes); await writer.StoreAsync(); writer.DetachStream(); }
                stream.Seek(0);
                BitmapImage image = new(); await image.SetSourceAsync(stream);
                if (!IsCurrent()) return;
                item.Preview = image; item.PreviewKey = theme + renderKey;
            }
            if (IsCurrent()) { presentationReady = true; UpdatePresentationHeader(); }
        }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            if (!IsCurrent()) return;
            CanvasPresentationPanel.ShowError($"Could not load presentation: {exception.Message}");
            UpdatePresentationHeader();
        }
    }
    private void ResetPresentationSession(bool refresh = true)
    {
        InvalidatePresentation(delayed: true);
        if (!refresh) presentationRefreshTimer?.Stop();
        presentationPanelContext = null; presentationPanelKey = null;
        presentationBackground = null;
        if (!isDisposed) CanvasPresentationPanel.Clear(currentDocumentPath is not null || currentCollaborationRoom is not null);
    }
    private void PresentationStartHeaderButton_Click(object sender, RoutedEventArgs args)
    {
        UpdatePresentationHeader();
        if (!PresentationStartHeaderButton.IsEnabled) return;
        var slides = CanvasPresentationPanel.Slides.Where(item => !item.Page.IsHidden && item.Preview is not null)
            .Select(item => new PresentationWindowSlide(item.Title, item.Page, item.Preview!)).ToArray();
        presentationWindow?.Close();
        var window = new PresentationWindow(currentDocumentPath is { } path ? Path.GetFileNameWithoutExtension(path) : currentCollaborationRoom?.Name ?? "Presentation", slides, CanvasPresentationPanel.SelectedSlideId, AppWindow.Position);
        presentationWindow = window;
        window.Closed += (_, _) => { if (ReferenceEquals(presentationWindow, window)) presentationWindow = null; };
        window.Activate();
    }
    private async Task RelocatePresentationAsync(string oldPath, string newPath)
    {
        if (currentDocumentPath is { } current && IsPathInside(current, oldPath)) ResetPresentationSession(refresh: false);
        try { await presentationStore.RelocateAsync(oldPath, newPath); editedPresentationConfigurations.Clear(); }
        catch (Exception exception) { if (!isDisposed) await ShowErrorDialogAsync("File moved; presentation settings could not be moved", exception.Message); }
    }
    private async Task RemovePresentationAsync(string path)
    {
        if (currentDocumentPath is { } current && IsPathInside(current, path)) ResetPresentationSession(refresh: false);
        try { await presentationStore.RemoveUnderAsync(path); editedPresentationConfigurations.Clear(); }
        catch (Exception exception) { if (!isDisposed) await ShowErrorDialogAsync("File deleted; presentation settings could not be removed", exception.Message); }
    }
    private async Task DisposePresentationAsync()
    {
        presentationRefreshTimer?.Stop(); presentationCancellation.Cancel(); presentationWindow?.Close();
        try { await Task.WhenAll(presentationTasks.ToArray()); }
        catch (Exception) { }
        presentationCancellation.Dispose(); presentationStore.Dispose();
    }
}
