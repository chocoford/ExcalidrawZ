using System.Text.Json;
using System.Text.Json.Nodes;
using ExcalidrawZ.Canvas.Bridge;
using ExcalidrawZ.Canvas.Hosting;
using ExcalidrawZ.Canvas.Input;
using ExcalidrawZ.Domain.Documents;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace ExcalidrawZ.App;

/// <summary>An isolated editable proposal. It cannot save into an existing drawing.</summary>
public sealed partial class AuxiliaryCanvasWindow : Window, IDisposable
{
    private readonly WebView2 view = new();
    private readonly WebViewCanvasHost host;
    private readonly Grid root = new() { RowDefinitions = { new() { Height = GridLength.Auto }, new() { Height = new GridLength(1, GridUnitType.Star) }, new() { Height = GridLength.Auto } } };
    private readonly InfoBar status = new() { IsClosable = false };
    private readonly Grid toolbar;
    private readonly StackPanel actions = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly string contextId = "proposal-" + Guid.NewGuid().ToString("N");
    private readonly Func<ExcalidrawDocument, Task>? save;
    private readonly CancellationTokenSource cancellation = new();
    private readonly IReadOnlyList<string> toolOrder;
    private readonly Dictionary<string, Button> toolButtons = new(StringComparer.Ordinal);
    private bool hasLoadedDocument;
    private bool supportsFreehandAutoClose;
    private bool freehandAutoCloseEnabled = true;
    private ScreenAnnotationPresentation? annotationPresentation;
    private bool closed;
    public bool IsClosed => closed;
    public string? CheckpointId { get; set; }
    public event EventHandler? SceneChanged;

    public AuxiliaryCanvasWindow(string title, Func<ExcalidrawDocument, Task>? save, IReadOnlyList<string>? orderedTools = null)
    {
        this.save = save; Title = title + AppText.Get("ExcalidrawZ_05ea93a");
        host = new(view, userDataFolder: AppProfile.WebViewDataPath);
        toolOrder = orderedTools?.ToArray() ?? ["selection", "rectangle", "ellipse", "arrow", "freedraw", "text", "eraser", "hand"];
        root.Background = (Brush)Application.Current.Resources["ApplicationPageBackgroundThemeBrush"];
        toolbar = new() { ColumnDefinitions = { new() { Width = new GridLength(1, GridUnitType.Star) }, new() { Width = GridLength.Auto } }, Padding = new Thickness(8), ColumnSpacing = 8 };
        StackPanel tools = new() { Orientation = Orientation.Horizontal, Spacing = 2 };
        foreach (string tool in toolOrder)
        {
            int index = tools.Children.Count;
            string? shortcut = index < 10 && tool != "lasso" ? "1234567890"[index].ToString() : null;
            Grid icon = new() { Width = 28, Height = 26 };
            icon.Children.Add(new BitmapIcon { UriSource = new Uri($"ms-appx:///Assets/Toolbar/{tool}.png"), Width = 18, Height = 18 });
            if (shortcut is not null)
                icon.Children.Add(new TextBlock { Text = shortcut, FontSize = 8, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom });
            Button button = new() { Content = icon, Width = 36, Height = 34, Padding = new Thickness(0), Style = (Style)Application.Current.Resources["SubtleButtonStyle"] };
            string label = shortcut is null ? tool : $"{tool} ({shortcut})";
            ToolTipService.SetToolTip(button, label);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, label);
            button.Click += (_, _) => ActivateTool(tool);
            toolButtons.Add(tool, button);
            tools.Children.Add(button);
        }
        ScrollViewer toolScroll = new() { Content = tools, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
        toolbar.Children.Add(toolScroll);
        Button add = new() { Content = AppText.Get("SaveToMyFiles_8a42ecf"), Style = (Style)Application.Current.Resources["AccentButtonStyle"], IsEnabled = save is not null };
        add.Click += async (_, _) =>
        {
            add.IsEnabled = false;
            try { if (this.save is not null) await this.save(ExcalidrawDocument.Parse((await SnapshotAsync(cancellation.Token)).ToJsonString())); status.Message = AppText.Get("SavedToMyFiles_74c1118"); status.Severity = InfoBarSeverity.Success; status.IsOpen = true; }
            catch (Exception exception) { if (!closed) { status.Message = exception.Message; status.Severity = InfoBarSeverity.Error; status.IsOpen = true; } }
            finally { if (!closed) { add.IsEnabled = this.save is not null; if (annotationPresentation is not null) view.Focus(FocusState.Programmatic); } }
        };
        actions.Children.Add(add); Grid.SetColumn(actions, 1); toolbar.Children.Add(actions); root.Children.Add(toolbar); Grid.SetRow(view, 1); root.Children.Add(view);
        Grid.SetRow(status, 2); root.Children.Add(status); Content = root;
        host.MessageReceived += (_, message) =>
        {
            if (message.EventName == BridgeEvents.CanvasReady)
            {
                supportsFreehandAutoClose = message.HasCapability(BridgeEvents.SetFreehandAutoClose);
                SetFreehandAutoClose(freehandAutoCloseEnabled);
                ready.TrySetResult();
            }
            else if (message.EventName == BridgeEvents.DocumentChanged) SceneChanged?.Invoke(this, EventArgs.Empty);
            else if (message.EventName == BridgeEvents.KeyboardAction && hasLoadedDocument && !annotationBusy)
            {
                string key = message.Payload.GetProperty("key").GetString()!;
                if (CanvasKeyboardShortcuts.TryGetTool(key, toolOrder, out string? tool) && tool is not null)
                    ActivateTool(tool);
                else if (CanvasKeyboardShortcuts.IsToolLockKey(key))
                    host.Send(BridgeMessage.Create(BridgeEvents.ToggleToolLock, new { }));
            }
            else if (message.EventName == BridgeEvents.ToolChanged)
                UpdateToolSelection(message.Payload.GetProperty("tool").GetString());
            else if (message.EventName == BridgeEvents.ToolLockChanged)
                annotationToolbar?.SetLocked(message.Payload.GetProperty("isLocked").GetBoolean());
            else if (message.EventName == BridgeEvents.AnnotationSelectionChanged &&
                ExcalidrawZ.Canvas.Input.AnnotationSelection.Parse(message.Payload) is { } selection)
                UpdateAnnotationSelection(selection);
            else if (message.EventName == BridgeEvents.WindowCommandRequested && annotationToolbar is not null)
            {
                string? command = message.Payload.GetProperty("command").GetString();
                if (command == "save-file") SaveAnnotation();
                else if (command == "close-file") Close();
            }
        };
        host.MessageRejected += (_, error) => System.Diagnostics.Debug.WriteLine($"Auxiliary canvas: {error}");
        host.ProcessFailed += (_, _) =>
        {
            string surface = annotationPresentation is null ? "proposal" : "annotation";
            IOException error = new($"The {surface} canvas stopped. Close and reopen it.");
            ready.TrySetException(error);
            hasLoadedDocument = false;
            HideAnnotationSelection();
            if (annotationToolbar is not null) annotationToolbar.SetUnavailable(error.Message);
            else { status.Message = error.Message; status.Severity = InfoBarSeverity.Error; status.IsOpen = true; }
        };
        Closed += (_, _) => Dispose(); AppWindow.Resize(new SizeInt32(960, 680));
    }

    internal void SetFreehandAutoClose(bool enabled)
    {
        freehandAutoCloseEnabled = enabled;
        if (!closed && supportsFreehandAutoClose)
            host.Send(BridgeMessage.Create(BridgeEvents.SetFreehandAutoClose, new { enabled }));
    }

    public async Task InitializeAsync(CancellationToken token)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, cancellation.Token);
        await host.InitializeAsync(Path.Combine(AppContext.BaseDirectory, "CanvasContent"), port: 0,
            screenAnnotation: annotationPresentation is not null, language: AppText.CanvasLanguage);
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(30), linked.Token);
        if (annotationPresentation is null)
            await LoadAsync(JsonNode.Parse(ExcalidrawDocument.CreateEmpty().ToJson())!.AsObject(), linked.Token);
    }
    public async Task LoadAsync(JsonObject scene, CancellationToken token)
    {
        hasLoadedDocument = false;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, cancellation.Token);
        await host.Client.RequestAsync(BridgeMessage.Create(BridgeEvents.OpenDocument, new { document = scene, fileName = annotationPresentation is null ? "Proposal" : "Screen annotation", fileId = contextId }), BridgeEvents.DocumentLoaded, TimeSpan.FromSeconds(30), linked.Token);
        hasLoadedDocument = true;
        if (annotationPresentation is not null)
        {
            annotationToolbar!.Visibility = Visibility.Visible;
            annotationToolbar.UpdateViewport();
            await WaitForAnnotationCompositionAsync(linked.Token);
            if (!closed && !annotationBusy && !annotationCloseRequested)
            {
                annotationPresentation!.Reveal();
                view.IsHitTestVisible = true;
                view.Focus(FocusState.Programmatic);
            }
        }
    }
    public async Task<JsonArray> ConvertElementsAsync(JsonArray skeleton, CancellationToken token)
    {
        var reply = await host.Client.RequestAsync(BridgeMessage.Create(BridgeEvents.CreateElements, new { contextId, elements = skeleton }), BridgeEvents.ElementsCreated, TimeSpan.FromSeconds(30), token);
        return JsonNode.Parse(reply.GetProperty("elements").GetRawText())!.AsArray();
    }
    public async Task<JsonObject> SnapshotAsync(CancellationToken token)
    {
        var reply = await host.Client.RequestAsync(BridgeMessage.Create(BridgeEvents.RequestExport, new { contextId, format = "snapshot" }), BridgeEvents.DocumentExport, TimeSpan.FromSeconds(60), token);
        return JsonNode.Parse(reply.GetProperty("document").GetRawText())!.AsObject();
    }
    public double CanvasWidth => view.ActualWidth;
    public double CanvasHeight => view.ActualHeight;
    public nint NativeHandle => WinRT.Interop.WindowNative.GetWindowHandle(this);

    private void ActivateTool(string tool)
    {
        if (closed || !hasLoadedDocument || annotationBusy) return;
        host.Send(BridgeMessage.Create(BridgeEvents.SetTool, new { tool }));
        UpdateToolSelection(tool);
        view.Focus(FocusState.Programmatic);
    }

    private void UpdateToolSelection(string? tool)
    {
        foreach (var (key, button) in toolButtons)
            button.Foreground = (Brush)Application.Current.Resources[key == tool ? "CanvasToolbarActiveForegroundBrush" : "CanvasToolbarInactiveForegroundBrush"];
        annotationToolbar?.SelectTool(tool);
    }

    private static async Task WaitForAnnotationCompositionAsync(CancellationToken token)
    {
        TaskCompletionSource rendered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int frames = 0;
        void OnRendering(object? sender, object args)
        {
            if (++frames >= 2) rendered.TrySetResult();
        }
        CompositionTarget.Rendering += OnRendering;
        try { await rendered.Task.WaitAsync(TimeSpan.FromSeconds(5), token); }
        finally { CompositionTarget.Rendering -= OnRendering; }
    }
    public void AddAction(string title, Func<Task> action)
    {
        Button button = new() { Content = title };
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            try { await action(); }
            catch (Exception exception) { if (!closed) { status.Message = exception.Message; status.Severity = InfoBarSeverity.Error; status.IsOpen = true; } }
            finally { if (!closed) { button.IsEnabled = true; if (annotationPresentation is not null) view.Focus(FocusState.Programmatic); } }
        };
        actions.Children.Insert(Math.Max(0, actions.Children.Count - 1), button);
    }
    public async Task<byte[]> ExportPngAsync(CancellationToken token, JsonObject? annotationDocument = null)
    {
        JsonObject document = annotationDocument ?? await SnapshotAsync(token);
        if (annotationToolbar is not null)
        {
            if (annotationDocument is null) throw new InvalidOperationException(AppText.Get("AnAnnotationExportRequiresIts_b3c3a12"));
            var rendered = await host.Client.RequestAsync(BridgeMessage.Create(BridgeEvents.RequestPreview, new { document, theme = "light", fitToElements = false }),
                BridgeEvents.DocumentPreview, TimeSpan.FromSeconds(60), token);
            return DecodeImage(rendered.GetProperty("blobData").GetString()!);
        }
        var reply = await host.Client.RequestAsync(BridgeMessage.Create(BridgeEvents.RequestExport, new { contextId, document, format = "png", theme = "light", withBackground = true, embedScene = false, scale = 1 }), BridgeEvents.DocumentExport, TimeSpan.FromSeconds(60), token);
        string data = reply.GetProperty("blobData").GetString()!;
        return DecodeImage(data);
    }
    private static byte[] DecodeImage(string data) => Convert.FromBase64String(data.StartsWith("data:", StringComparison.Ordinal) ? data[(data.IndexOf(',') + 1)..] : data);
    public void Dispose()
    {
        if (annotationPresentation is not null) RecordAnnotationSaveEvent("Window closed");
        if (closed) return; closed = true; annotationSelectionTimer?.Stop(); annotationSelectionPanel?.CloseOpenFlyout();
        cancellation.Cancel(); annotationPresentation?.Dispose(); SystemBackdrop = null;
        host.Dispose(); view.Close(); cancellation.Dispose(); ready.TrySetCanceled();
    }
}
