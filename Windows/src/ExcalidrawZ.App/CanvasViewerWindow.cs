using System.Text.Json;
using ExcalidrawZ.Canvas.Bridge;
using ExcalidrawZ.Canvas.Hosting;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace ExcalidrawZ.App;

/// <summary>A clean audience surface. Presenter controls remain in editor windows.</summary>
public sealed class CanvasViewerWindow : Window, IDisposable
{
    private readonly Grid root = new() { Background = (Brush)Application.Current.Resources["ApplicationPageBackgroundThemeBrush"] };
    private readonly WebView2 view = new() { IsHitTestVisible = false, IsTabStop = false, Opacity = 0 };
    private readonly Border placeholder;
    private readonly TextBlock status = new() { Text = "Preparing viewer…", TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
    private readonly ProgressRing progress = new() { Width = 24, Height = 24, IsActive = true };
    private readonly Button retry = new() { Content = "Retry", HorizontalAlignment = HorizontalAlignment.Center, Visibility = Visibility.Collapsed };
    private readonly WebViewCanvasHost host;
    private readonly string sessionId;
    private TaskCompletionSource coreReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource lifetime = new();
    private bool ready, closed, failed;
    private string? contextId;
    private long expectedSequence = -1;
    public event EventHandler? RetryRequested;
    public event EventHandler<JsonElement>? ScenePresented;

    public CanvasViewerWindow(string sessionId)
    {
        this.sessionId = sessionId; Title = "Canvas Viewer — ExcalidrawZ";
        StackPanel message = new() { Spacing = 12, MaxWidth = 420, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        message.Children.Add(progress); message.Children.Add(status); message.Children.Add(retry);
        placeholder = new() { Background = root.Background, Child = message, Padding = new Thickness(32) };
        root.Children.Add(view); root.Children.Add(placeholder); Content = root;
        host = new(view);
        host.MessageReceived += (_, message) =>
        {
            if (message.EventName == BridgeEvents.CanvasReady) { ready = true; coreReady.TrySetResult(); }
            else if (message.EventName == BridgeEvents.ViewerUpdated && message.Payload.GetProperty("sessionId").GetString() == sessionId &&
                message.Payload.GetProperty("contextId").GetString() == contextId && message.Payload.GetProperty("sequence").GetInt64() == expectedSequence)
            {
                view.Opacity = 1; placeholder.Visibility = Visibility.Collapsed; progress.IsActive = false; failed = false;
                ScenePresented?.Invoke(this, message.Payload);
            }
            else if (message.EventName == BridgeEvents.BridgeError) ShowFailure("The viewer could not update. Try connecting again.");
        };
        host.ProcessFailed += (_, _) => { ready = false; coreReady.TrySetException(new IOException("The viewer stopped.")); ShowFailure("The viewer stopped. Try connecting again."); };
        retry.Click += (_, _) => RetryRequested?.Invoke(this, EventArgs.Empty);
        KeyboardAccelerator fullScreen = new() { Key = Windows.System.VirtualKey.F11 };
        fullScreen.Invoked += (_, args) => { args.Handled = true; AppWindow.SetPresenter(AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen ? AppWindowPresenterKind.Overlapped : AppWindowPresenterKind.FullScreen); };
        KeyboardAccelerator escape = new() { Key = Windows.System.VirtualKey.Escape };
        escape.Invoked += (_, args) => { if (AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen) { args.Handled = true; AppWindow.SetPresenter(AppWindowPresenterKind.Overlapped); } };
        root.KeyboardAccelerators.Add(fullScreen); root.KeyboardAccelerators.Add(escape);
        Closed += (_, _) => Dispose(); AppWindow.Resize(new SizeInt32(960, 640));
    }

    public async Task InitializeAsync()
    {
        await host.InitializeAsync(Path.Combine(AppContext.BaseDirectory, "CanvasContent"), port: 0, viewer: true);
        await coreReady.Task.WaitAsync(TimeSpan.FromSeconds(30), lifetime.Token);
    }

    public async Task ReconnectAsync()
    {
        ready = false; failed = false; contextId = null;
        ShowPlaceholder("Connecting to canvas…", true, false);
        coreReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await host.NavigateToEditorAsync();
        await coreReady.Task.WaitAsync(TimeSpan.FromSeconds(30), lifetime.Token);
    }

    public void Dispose()
    {
        if (closed) return;
        closed = true; ready = false; lifetime.Cancel(); coreReady.TrySetCanceled(); host.Dispose(); view.Close(); lifetime.Dispose();
    }

    public void Configure(bool followCamera, bool pointerVisible, string pointerColor)
    {
        if (!ready || closed) return;
        view.IsHitTestVisible = !followCamera; view.IsTabStop = !followCamera;
        host.Send(BridgeMessage.Create(BridgeEvents.SetViewerOptions, new { sessionId, followCamera, pointerVisible, pointerColor }));
    }

    public void SetAvailability(string state, string? context)
    {
        if (closed) return;
        if (state == "ready" && context == contextId && !failed) return;
        contextId = state == "ready" ? context : null;
        expectedSequence = -1;
        ShowPlaceholder(state == "waiting" ? "Open a drawing in an editor window to show it here." : state == "locked" ? "Unlock the drawing in its editor to show it here." : "Connecting to canvas…", state is not ("waiting" or "locked"), false);
        HidePointer();
    }

    public void ShowFailure(string message) { failed = true; ShowPlaceholder(message, false, true); }
    private void ShowPlaceholder(string message, bool loading, bool canRetry)
    {
        status.Text = message; progress.IsActive = loading; progress.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
        retry.Visibility = canRetry ? Visibility.Visible : Visibility.Collapsed; placeholder.Visibility = Visibility.Visible; view.Opacity = 0;
    }

    public void Update(JsonElement scene, double width, double height, string contextId, long sequence = 0)
    {
        if (!ready || closed) return;
        if (this.contextId != contextId) SetAvailability("ready", contextId);
        expectedSequence = sequence;
        host.Send(BridgeMessage.Create(BridgeEvents.UpdateViewer, new { scene, sessionId, contextId, sequence, width = Math.Max(1, width), height = Math.Max(1, height) }));
    }

    public void UpdatePointer(JsonElement frame)
    {
        if (ready && !closed && frame.GetProperty("contextId").GetString() == contextId)
            host.Send(BridgeMessage.Create(BridgeEvents.UpdateViewerPointer, frame));
    }

    public void UpdateFrame(JsonElement frame)
    {
        if (!ready || closed || frame.GetProperty("sessionId").GetString() != sessionId) return;
        string context = frame.GetProperty("contextId").GetString()!;
        if (contextId != context) SetAvailability("ready", context);
        expectedSequence = frame.GetProperty("sequence").GetInt64();
        host.Send(BridgeMessage.Create(BridgeEvents.UpdateViewer, frame));
    }

    public void HidePointer()
    {
        if (ready && !closed) host.Send(BridgeMessage.Create(BridgeEvents.HideViewer, new { sessionId }));
    }
}
