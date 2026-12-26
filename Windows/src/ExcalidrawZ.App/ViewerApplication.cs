using ExcalidrawZ.Storage.Viewer;
using Microsoft.UI.Dispatching;
namespace ExcalidrawZ.App;
internal sealed class ViewerApplication : IAsyncDisposable
{
    private readonly DispatcherQueue dispatcher = DispatcherQueue.GetForCurrentThread();
    private readonly ViewerRelayCoordinator coordinator = new();
    private readonly ViewerPipeServer server = new(ViewerRuntime.HubName);
    private readonly CanvasViewerWindow window;
    private bool closed;
    private int disposed;
    internal ViewerApplication()
    {
        window = new(coordinator.SessionId);
        coordinator.Audience += message =>
        {
            switch (message.Kind)
            {
                case "activate": window.Activate(); break;
                case "availability": window.SetAvailability(message.Payload.GetProperty("state").GetString()!, message.Payload.GetProperty("contextId").GetString()); break;
                case "options": window.Configure(message.Payload.GetProperty("followCamera").GetBoolean(), message.Payload.GetProperty("pointerVisible").GetBoolean(), message.Payload.GetProperty("pointerColor").GetString()!); break;
                case "scene": window.UpdateFrame(message.Payload); break;
                case "pointer": window.UpdatePointer(message.Payload); break;
                case "failed": window.ShowFailure(message.Payload.GetProperty("message").GetString() ?? "The canvas could not be mirrored."); break;
            }
        };
        server.Connected += pipe =>
        {
            pipe.Received += message => dispatcher.TryEnqueue(() =>
            {
                if (closed) return;
                try { coordinator.Receive(pipe, message); }
                catch (Exception error) when (error is InvalidOperationException or KeyNotFoundException or FormatException or System.Text.Json.JsonException or InvalidDataException)
                { coordinator.Disconnect(pipe); _ = pipe.DisposeAsync().AsTask(); }
            });
            pipe.Disconnected += () => dispatcher.TryEnqueue(() => { if (!closed) coordinator.Disconnect(pipe); });
        };
        window.ScenePresented += (_, frame) => coordinator.Acknowledge(frame);
        window.RetryRequested += (_, _) => _ = RetryAsync();
        window.Closed += (_, _) => { closed = true; _ = DisposeAsync().AsTask(); };
    }
    internal async Task StartAsync()
    {
        server.Start(); window.Activate();
        try { await window.InitializeAsync(); coordinator.SetAudienceReady(true); await ViewerRuntime.DiscoverEditorsAsync(); }
        catch (Exception error) { window.ShowFailure(error.Message); }
    }
    private async Task RetryAsync()
    {
        coordinator.SetAudienceReady(false);
        try { await window.ReconnectAsync(); coordinator.SetAudienceReady(true); }
        catch (Exception error) { window.ShowFailure(error.Message); }
    }
    public async ValueTask DisposeAsync() { if (Interlocked.Exchange(ref disposed, 1) != 0) return; closed = true; await server.DisposeAsync(); }
}
