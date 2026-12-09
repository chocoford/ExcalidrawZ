using System.Text.Json.Nodes;
using ExcalidrawZ.App.Views;
using ExcalidrawZ.Canvas.Bridge;
using ExcalidrawZ.Domain.Documents;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace ExcalidrawZ.App;

public sealed partial class AuxiliaryCanvasWindow
{
    private ScreenAnnotationToolbar? annotationToolbar;
    private ScreenAnnotationSessionOptions? annotationOptions;
    private bool annotationBusy;
    private bool annotationCloseRequested;
    private Image? frozenBackground;
    private ScreenAnnotationRegionView? annotationRegionView;
    private RectInt32? lastAnnotationCaptureRegion;
    private RectInt32 annotationDisplayBounds;
    private DesktopCapture? frozenCapture;
    private string annotationSaveStage = "Preparing to save";
    private RectInt32? annotationCaptureRegion;
    internal bool IsAnnotationFrozen => frozenCapture is not null;
    internal CancellationToken AnnotationCancellation => cancellation.Token;
    internal RectInt32? AnnotationCaptureRegion => annotationCaptureRegion;
    internal ScreenAnnotationViewportArea? AnnotationExportArea => AnnotationCaptureRegion is { } area
        ? ScreenAnnotationViewportArea.FromPixels(area.X, area.Y, area.Width, area.Height,
            annotationDisplayBounds.Width, annotationDisplayBounds.Height, CanvasWidth, CanvasHeight) : null;

    internal void EnableScreenAnnotation(RectInt32 bounds, ScreenAnnotationSessionOptions options)
    {
        annotationOptions = options;
        annotationCaptureRegion = options.CaptureRegion;
        annotationDisplayBounds = bounds;
        root.RequestedTheme = options.Theme;
        var renderArea = options.CaptureRegion;
        // Keep the startup/save renderer's one-pixel region inside the capture area,
        // including when a tiny selection is far from the monitor's top-left corner.
        annotationPresentation = new ScreenAnnotationPresentation(NativeHandle,
            renderArea is { } r ? r.X + r.Width / 2 : 0, renderArea is { } s ? s.Y + s.Height / 2 : 0);
        SystemBackdrop = new ScreenAnnotationBackdrop();
        root.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        view.DefaultBackgroundColor = Microsoft.UI.Colors.Transparent;
        // WinUI also paints a theme brush behind WebView2's composition bridge. Scope its
        // resource overrides to this control; an alpha-zero browser background alone is insufficient.
        view.Resources["BrushForThemeBackgroundColor"] = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        view.Resources["BrushForThemeBackgroundColor_HC"] = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        frozenBackground = new Image { Stretch = Stretch.Fill, IsHitTestVisible = false };
        Grid.SetRow(frozenBackground, 1); root.Children.Insert(0, frozenBackground);
        {
            annotationRegionView = new() { Visibility = Visibility.Collapsed };
            annotationRegionView.SelectionChanged += area =>
            {
                if (CanvasWidth <= 0 || CanvasHeight <= 0) return;
                int left = Math.Clamp((int)Math.Round(area.X * bounds.Width / CanvasWidth), 0, bounds.Width - 1), top = Math.Clamp((int)Math.Round(area.Y * bounds.Height / CanvasHeight), 0, bounds.Height - 1);
                int right = Math.Clamp((int)Math.Round((area.X + area.Width) * bounds.Width / CanvasWidth), left + 1, bounds.Width), bottom = Math.Clamp((int)Math.Round((area.Y + area.Height) * bounds.Height / CanvasHeight), top + 1, bounds.Height);
                annotationCaptureRegion = new(left, top, right - left, bottom - top);
                annotationPresentation.SetRenderPoint(left + (right - left) / 2, top + (bottom - top) / 2);
            };
            annotationRegionView.InteractionStarted += HideAnnotationSelection;
            annotationRegionView.InteractionCompleted += () => view.Focus(FocusState.Programmatic);
            Grid.SetRow(annotationRegionView, 1); Microsoft.UI.Xaml.Controls.Canvas.SetZIndex(annotationRegionView, 1000);
            root.Children.Add(annotationRegionView);
        }
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsResizable = false; presenter.IsMaximizable = false; presenter.IsMinimizable = false;
            presenter.IsAlwaysOnTop = true;
        }
        AppWindow.MoveAndResize(bounds);
        root.RowDefinitions[0].Height = new GridLength(0);
        toolbar.Visibility = Visibility.Collapsed;
        view.IsHitTestVisible = false;
        annotationToolbar = new(toolOrder, options.Preferences, options.Placement) { Visibility = Visibility.Collapsed };
        annotationToolbar.ToolRequested += (_, tool) => ActivateTool(tool);
        annotationToolbar.LockRequested += (_, _) =>
        {
            if (!annotationBusy) host.Send(BridgeMessage.Create(BridgeEvents.ToggleToolLock, new { }));
            view.Focus(FocusState.Programmatic);
        };
        annotationToolbar.CloseRequested += (_, _) => Close();
        annotationToolbar.RestoreCanvasFocus += (_, _) => { if (!closed && !annotationBusy) view.Focus(FocusState.Programmatic); };
        annotationToolbar.SaveRequested += (_, _) => SaveAnnotation();
        annotationToolbar.SetCaptureArea(annotationCaptureRegion is not null);
        annotationToolbar.CaptureAreaRequested += (_, area) => _ = RunAnnotationActionAsync(AppText.Get("ChoosingCaptureRange_6fee3f9"), () => ChooseAnnotationAreaAsync(area));
        annotationToolbar.ChooseFileRequested += (_, _) => _ = RunAnnotationActionAsync(AppText.Get("ChoosingADrawing_be2315d"), async () =>
        {
            if (options.ChooseFileAsync is not null && await options.ChooseFileAsync() is { } path) annotationToolbar.SelectFile(path);
            return null;
        });
        annotationToolbar.FreezeRequested += (_, _) =>
        {
            // ToggleButton clicks change IsChecked before the capture has succeeded.
            annotationToolbar.SetFrozen(frozenCapture is not null);
            _ = RunAnnotationActionAsync(frozenCapture is null ? AppText.Get("FreezingScreen_bb283e5") : AppText.Get("ResumingLiveScreen_d044823"), ToggleAnnotationFreezeAsync);
        };
        annotationToolbar.ClearRequested += (_, _) => _ = RunAnnotationActionAsync(AppText.Get("ClearingAnnotations_bab1ae1"), async () =>
        {
            await UpdateAnnotationAsync("clear"); return "Annotations cleared";
        });
        annotationToolbar.PreferencesChanged += (_, value) => _ = PersistAnnotationAsync(() => options.PreferencesChangedAsync(value));
        annotationToolbar.PlacementChanged += (_, value) => _ = PersistAnnotationAsync(() => options.PlacementChangedAsync(value));
        Grid.SetRow(annotationToolbar, 1); Microsoft.UI.Xaml.Controls.Canvas.SetZIndex(annotationToolbar, 2000); root.Children.Add(annotationToolbar);
        InitializeAnnotationSelection();
        root.SizeChanged += (_, _) => { annotationToolbar.UpdateViewport(); UpdateAnnotationRegion(); };
        view.SizeChanged += (_, _) => UpdateAnnotationRegion();
        KeyboardAccelerator escape = new() { Key = Windows.System.VirtualKey.Escape };
        escape.Invoked += (_, args) => { if (annotationBusy) return; args.Handled = true;
            if (annotationSelectionPanel?.CloseOpenFlyout() != true && !annotationToolbar.CloseOpenFlyout()) Close();
        }; root.KeyboardAccelerators.Add(escape);
    }

    private void UpdateAnnotationRegion()
    {
        if (CanvasWidth <= 0 || CanvasHeight <= 0) return;
        if (AnnotationExportArea is not { } area)
        {
            annotationPresentation!.SetRenderPoint(0, 0);
            annotationRegionView!.Visibility = Visibility.Collapsed;
            return;
        }
        annotationRegionView!.Visibility = Visibility.Visible;
        if (annotationCaptureRegion is { } pixels) annotationPresentation!.SetRenderPoint(pixels.X + pixels.Width / 2, pixels.Y + pixels.Height / 2);
        annotationRegionView.SetSelection(area);
    }

    private Task<string?> ChooseAnnotationAreaAsync(bool area)
    {
        if (!area)
        {
            lastAnnotationCaptureRegion = annotationCaptureRegion;
            annotationCaptureRegion = null; UpdateAnnotationRegion(); annotationToolbar!.SetCaptureArea(false); return Task.FromResult<string?>(null);
        }
        annotationRegionView!.Visibility = Visibility.Visible;
        if (lastAnnotationCaptureRegion is { } previous) annotationCaptureRegion = previous;
        else
        {
            var initial = ScreenAnnotationRegionGeometry.Initial(CanvasWidth, CanvasHeight);
            annotationCaptureRegion = new((int)(initial.X * annotationDisplayBounds.Width / CanvasWidth), (int)(initial.Y * annotationDisplayBounds.Height / CanvasHeight),
                (int)(initial.Width * annotationDisplayBounds.Width / CanvasWidth), (int)(initial.Height * annotationDisplayBounds.Height / CanvasHeight));
        }
        UpdateAnnotationRegion(); annotationToolbar!.SetCaptureArea(true); return Task.FromResult<string?>(null);
    }

    internal Microsoft.UI.Xaml.XamlRoot AnnotationXamlRoot => root.XamlRoot;

    internal async Task<JsonObject> CreateAnnotationDocumentAsync(DesktopCapture image, string mimeType, string mode, CancellationToken token)
    {
        var area = AnnotationExportArea;
        var reply = await host.Client.RequestAsync(BridgeMessage.Create(BridgeEvents.PrepareScreenAnnotation, new
        {
            contextId,
            options = new { mode,
                image = new { dataURL = $"data:{mimeType};base64," + Convert.ToBase64String(image.Png), mimeType,
                    width = image.Width, height = image.Height, created = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() },
                viewportRect = new { x = 0, y = 0, width = CanvasWidth, height = CanvasHeight },
                selectionRect = area is { } selected ? new { x = selected.X, y = selected.Y, width = selected.Width, height = selected.Height } : null }
        }), BridgeEvents.ScreenAnnotationPrepared, TimeSpan.FromSeconds(30), token);
        return JsonNode.Parse(reply.GetProperty("document").GetRawText())!.AsObject();
    }

    internal async Task<T> ShowAnnotationDialogAsync<T>(Func<Task<T>> show)
    {
        annotationPresentation!.Reveal();
        try { return await show(); }
        finally { if (!closed) annotationPresentation.Conceal(); }
    }

    private void SaveAnnotation()
    {
        if (annotationToolbar is null || annotationOptions is null) return;
        var preferences = annotationToolbar.Preferences;
        _ = RunAnnotationActionAsync(AppText.Get("SavingAnnotation_b16db02"), () => SaveAndCloseAnnotationAsync(preferences));
    }

    internal async Task<string?> SaveAndCloseAnnotationAsync(ExcalidrawZ.Domain.Preferences.ScreenAnnotationPreferences preferences)
    {
        SetAnnotationSaveStage(AppText.Get("PreparingToSave_afd8752"));
        CancellationToken token = cancellation.Token;
        annotationPresentation!.Conceal();
        try
        {
            // Capture can temporarily exclude the overlay from remote/screen-capture output.
            // Keep it concealed through encoding and persistence so restoring capture affinity
            // cannot expose the annotation again just before its successful close.
            await ScreenCaptureService.WaitForDesktopAsync();
            token.ThrowIfCancellationRequested();
            string? result = await annotationOptions!.SaveAsync(preferences);
            RecordAnnotationSaveEvent(result is null ? "Save canceled" : "Save completed");
            // Null means the native save picker was canceled. Errors propagate to the toolbar.
            if (result is not null && !closed)
            {
                annotationCloseRequested = true;
                RecordAnnotationSaveEvent("Close requested");
                try { Close(); }
                catch { annotationCloseRequested = false; throw; }
                RecordAnnotationSaveEvent(closed ? "Close returned: closed" : "Close returned: pending");
            }
            return null;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            RecordAnnotationSaveEvent("Save failed", exception);
            string detail = string.IsNullOrWhiteSpace(exception.Message) ? exception.GetType().Name : exception.Message;
            throw new IOException(AppText.Format("FailedXX_33de6e3", annotationSaveStage, detail, exception.HResult), exception);
        }
        finally
        {
            if (!closed && !annotationCloseRequested) annotationPresentation.Reveal();
        }
    }

    internal void SetAnnotationSaveStage(string stage)
    {
        annotationSaveStage = stage;
        RecordAnnotationSaveEvent(stage);
    }

    [System.Diagnostics.Conditional("DEBUG")]
    internal void RecordAnnotationSaveEvent(string stage, Exception? error = null)
    {
        try
        {
            // Development diagnostics contain stages/errors only, never drawing or clipboard data.
            string line = $"{DateTimeOffset.UtcNow:O} {contextId} {stage}\n";
            if (error is not null) line += error + "\n";
            File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "annotation-save.log"), line);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        { System.Diagnostics.Debug.WriteLine(exception.Message); }
    }

    private async Task RunAnnotationActionAsync(string message, Func<Task<string?>> action)
    {
        if (closed || annotationBusy || !hasLoadedDocument || annotationToolbar is null) return;
        annotationBusy = true; annotationToolbar.SetBusy(true, message); view.IsHitTestVisible = false;
        HideAnnotationSelection();
        string? result = null; bool error = false;
        try { result = await action(); }
        catch (OperationCanceledException) { }
        catch (Exception exception) { result = exception.Message; error = true; }
        finally
        {
            annotationBusy = false;
            if (!closed && !annotationCloseRequested)
            {
                annotationToolbar.SetBusy(false);
                if (error && result is not null) annotationToolbar.ShowStatus(result, error: true);
                view.IsHitTestVisible = true; view.Focus(FocusState.Programmatic);
                if (annotationSelection is { } current) UpdateAnnotationSelection(current);
            }
        }
    }

    private async Task PersistAnnotationAsync(Func<Task> savePreferences)
    {
        try { await savePreferences(); }
        catch (Exception exception) { if (!closed) annotationToolbar?.ShowStatus(exception.Message, error: true); }
    }

    private async Task UpdateAnnotationAsync(string action, JsonObject? document = null)
    {
        await host.Client.RequestAsync(BridgeMessage.Create(BridgeEvents.UpdateScreenAnnotation, new { contextId, action, document }),
            BridgeEvents.ScreenAnnotationUpdated, TimeSpan.FromSeconds(30), cancellation.Token);
    }

    internal async Task<string?> ToggleAnnotationFreezeAsync()
    {
        if (frozenCapture is not null)
        {
            frozenBackground!.Source = null;
            frozenCapture = null;
            annotationToolbar!.SetFrozen(false);
            return AppText.Get("AnnotationLiveScreen");
        }
        CancellationToken token = cancellation.Token;
        DesktopCapture captured = await annotationOptions!.CaptureAsync(token);
        var image = await DecodeAnnotationBackgroundAsync(captured.Png, token);
        token.ThrowIfCancellationRequested();
        // A separate native background leaves the drawing, camera and undo history untouched.
        frozenBackground!.Source = image;
        frozenCapture = captured;
        annotationToolbar!.SetFrozen(true);
        return "Screen frozen";
    }

    internal Task<DesktopCapture> CaptureAnnotationBackgroundAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return frozenCapture is { } captured ? Task.FromResult(captured) : annotationOptions!.CaptureAsync(token);
    }

    private static async Task<ImageSource> DecodeAnnotationBackgroundAsync(byte[] bytes, CancellationToken token)
    {
        using Windows.Storage.Streams.InMemoryRandomAccessStream stream = new();
        using (var writer = new Windows.Storage.Streams.DataWriter(stream.GetOutputStreamAt(0)))
        { writer.WriteBytes(bytes); await writer.StoreAsync().AsTask(token); writer.DetachStream(); }
        stream.Seek(0);
        Microsoft.UI.Xaml.Media.Imaging.BitmapImage image = new();
        await image.SetSourceAsync(stream).AsTask(token);
        return image;
    }
}
