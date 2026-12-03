using System.Diagnostics;
using System.Text.Json;
using ExcalidrawZ.Canvas.Bridge;
using ExcalidrawZ.Canvas.Hosting;
using ExcalidrawZ.Storage.Viewer;
using Microsoft.UI.Xaml;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private readonly ViewerPipeServer viewerAnnouncements = new(ViewerRuntime.EditorName);
    private readonly CancellationTokenSource viewerLifetime = new();
    private ViewerPipe? viewerConnection;
    private string? viewerSessionId, viewerBindingContext, viewerAvailability;
    private WebViewCanvasHost? viewerTrackingHost;
    private bool connectingViewer, applyingViewerOptions;
    private long viewerLastFocused = DateTime.UtcNow.Ticks;
    private object ViewerOptionsPayload => new { followCamera = preferencesService.Preferences.ViewerFollowsCamera,
        pointerVisible = preferencesService.Preferences.ViewerPointerVisible, pointerColor = preferencesService.Preferences.ViewerPointerColor };

    private void InitializeViewerPeer()
    {
        Directory.CreateDirectory(ViewerRuntime.Registry); File.WriteAllText(ViewerRuntime.Registration, "");
        viewerAnnouncements.Connected += pipe => pipe.Received += message =>
        {
            if (message.Kind == "viewer-ready")
            { pipe.Send(ViewerMessage.Create("received", new { })); DispatcherQueue.TryEnqueue(() => _ = ConnectViewerAsync()); }
        };
        viewerAnnouncements.Start();
        Activated += (_, args) =>
        {
            if (args.WindowActivationState == WindowActivationState.Deactivated) return;
            viewerLastFocused = DateTime.UtcNow.Ticks;
            if (viewerConnection is null) _ = ConnectViewerAsync();
            else viewerConnection.Send(ViewerMessage.Create("focus", new { focusedAt = viewerLastFocused }));
        };
        ViewerControlsControl.OptionsChanged += async () =>
        {
            if (applyingViewerOptions) return;
            var preferences = preferencesService.Preferences;
            preferences.ViewerFollowsCamera = ViewerControlsControl.FollowCamera;
            preferences.ViewerPointerVisible = ViewerControlsControl.PointerVisible;
            preferences.ViewerPointerColor = ViewerControlsControl.PointerColor;
            viewerConnection?.Send(ViewerMessage.Create("options", ViewerOptionsPayload));
            await preferencesService.SaveAsync();
        };
    }
    private async Task OpenCanvasViewerAsync()
    {
        if (!CanUseCanvasMenuCommands) return;
        await ConnectViewerAsync();
        if (viewerConnection is null)
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { Arguments = "--canvas-viewer", UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden });
            for (int attempt = 0; attempt < 40 && viewerConnection is null; attempt++) { await Task.Delay(250, viewerLifetime.Token); await ConnectViewerAsync(); }
        }
        if (viewerConnection is null) throw new IOException("The Viewer could not start. Try opening it again.");
        viewerConnection.Send(ViewerMessage.Create("focus", new { focusedAt = DateTime.UtcNow.Ticks }));
        viewerConnection.Send(ViewerMessage.Create("activate", new { }));
    }
    private async Task ConnectViewerAsync()
    {
        if (isDisposed || connectingViewer || viewerConnection is not null) return;
        connectingViewer = true;
        try
        {
            var pipe = await ViewerPipe.ConnectAsync(ViewerRuntime.HubName, viewerLifetime.Token);
            if (pipe is null) return;
            if (isDisposed) { await pipe.DisposeAsync(); return; }
            viewerConnection = pipe;
            pipe.Received += message => DispatcherQueue.TryEnqueue(() => ReceiveViewerMessage(pipe, message));
            pipe.Disconnected += () => DispatcherQueue.TryEnqueue(() =>
            {
                if (!ReferenceEquals(viewerConnection, pipe)) return;
                StopViewerTracking(); viewerConnection = null; viewerSessionId = null; viewerAvailability = null; ViewerControlsSurface.Visibility = Visibility.Collapsed;
                _ = pipe.DisposeAsync().AsTask();
            });
            pipe.Start(); pipe.Send(ViewerMessage.Create("hello", new { focusedAt = viewerLastFocused, options = ViewerOptionsPayload }));
        }
        catch (OperationCanceledException) when (viewerLifetime.IsCancellationRequested) { }
        finally { connectingViewer = false; }
    }
    private void ReceiveViewerMessage(ViewerPipe pipe, ViewerMessage message)
    {
        if (isDisposed || !ReferenceEquals(viewerConnection, pipe)) return;
        if (message.Kind == "welcome") { viewerSessionId = message.Payload.GetProperty("sessionId").GetString(); viewerAvailability = null; UpdateViewerBinding(); }
        else if (message.Kind == "options")
        {
            var p = preferencesService.Preferences;
            p.ViewerFollowsCamera = message.Payload.GetProperty("followCamera").GetBoolean(); p.ViewerPointerVisible = message.Payload.GetProperty("pointerVisible").GetBoolean();
            p.ViewerPointerColor = message.Payload.GetProperty("pointerColor").GetString()!;
            applyingViewerOptions = true; ViewerControlsControl.SetOptions(p.ViewerFollowsCamera, p.ViewerPointerVisible, p.ViewerPointerColor); applyingViewerOptions = false;
        }
        else if (message.Kind == "start")
        {
            string? context = message.Payload.GetProperty("contextId").GetString();
            if (context is null || context != CurrentInsertContext || !ViewModel.IsCanvasReady || securityLockedDocumentPath is not null) { UpdateViewerBinding(); return; }
            StopViewerTracking(); viewerBindingContext = context; viewerTrackingHost = canvasHost;
            viewerTrackingHost?.Send(BridgeMessage.Create(BridgeEvents.SetViewerTracking, new { sessionId = viewerSessionId, enabled = true, streamScene = true }));
        }
        else if (message.Kind == "stop") StopViewerTracking();
        else if (message.Kind == "ack" && IsCurrentViewerFrame(message.Payload)) viewerTrackingHost?.Send(BridgeMessage.Create(BridgeEvents.AcknowledgeViewerScene, message.Payload));
    }
    private void UpdateViewerBinding()
    {
        if (isDisposed || viewerConnection is null || viewerSessionId is null) return;
        bool drawing = currentPage == MainPage.Canvas && (currentDocumentPath is not null || currentCollaborationRoom is not null || pendingDocumentLoad is not null || activeFileOpenTransition is not null);
        bool ready = drawing && ViewModel.IsCanvasReady && pendingDocumentLoad is null && activeFileOpenTransition is null && !IsCollaborationLoading && !activeCanvasSession.IsFaulted && securityLockedDocumentPath is null;
        string? context = ready ? CurrentInsertContext : null;
        ViewerControlsSurface.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        if (viewerBindingContext != context) StopViewerTracking();
        bool locked = drawing && securityLockedDocumentPath is not null;
        string signature = $"{drawing}|{ready}|{context}|{locked}";
        if (viewerAvailability == signature) return; viewerAvailability = signature;
        viewerConnection.Send(ViewerMessage.Create("availability", new { hasDrawing = drawing, ready, contextId = context, locked }));
    }
    private void StopViewerTracking()
    {
        viewerBindingContext = null;
        if (viewerTrackingHost is { } previous && viewerSessionId is { } id)
        { try { previous.Send(BridgeMessage.Create(BridgeEvents.SetViewerTracking, new { sessionId = id, enabled = false })); } catch (Exception error) when (error is InvalidOperationException or ObjectDisposedException) { } }
        viewerTrackingHost = null;
    }
    private bool IsCurrentViewerFrame(JsonElement frame) => viewerConnection is not null && frame.GetProperty("sessionId").GetString() == viewerSessionId &&
        frame.GetProperty("contextId").GetString() == viewerBindingContext && viewerBindingContext == CurrentInsertContext;
    private void ForwardViewerState(JsonElement frame) { if (IsCurrentViewerFrame(frame)) viewerConnection!.Send(new("pointer", frame)); }
    private void ForwardViewerScene(JsonElement frame) { if (IsCurrentViewerFrame(frame)) viewerConnection!.Send(new("scene", frame)); }
    private void ForwardViewerFailure(JsonElement frame) { if (IsCurrentViewerFrame(frame)) viewerConnection!.Send(new("failed", frame)); }
    private async Task DisposeViewerPeerAsync()
    {
        StopViewerTracking(); await viewerLifetime.CancelAsync();
        if (viewerConnection is { } pipe) await pipe.DisposeAsync(); await viewerAnnouncements.DisposeAsync();
        File.Delete(ViewerRuntime.Registration); viewerLifetime.Dispose();
    }
}
