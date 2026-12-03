using ExcalidrawZ.Storage.Viewer;
namespace ExcalidrawZ.App;
public partial class App
{
    private ViewerApplication? viewerApplication;
    private Mutex? viewerMutex;
    private async Task<bool> TryStartViewerAsync()
    {
        if (!Environment.GetCommandLineArgs().Contains("--canvas-viewer", StringComparer.Ordinal)) return false;
        viewerMutex = new Mutex(false, ViewerRuntime.HubName + ".owner");
        bool acquired;
        try { acquired = viewerMutex.WaitOne(0); } catch (AbandonedMutexException) { acquired = true; }
        if (!acquired)
        {
            for (int attempt = 0; attempt < 40; attempt++)
            {
                await using var pipe = await ViewerPipe.ConnectAsync(ViewerRuntime.HubName);
                if (pipe is null) { await Task.Delay(100); continue; }
                TaskCompletionSource received = new(TaskCreationOptions.RunContinuationsAsynchronously);
                pipe.Received += message => { if (message.Kind == "received") received.TrySetResult(); };
                pipe.Start(); pipe.Send(ViewerMessage.Create("activate", new { }));
                try { await received.Task.WaitAsync(TimeSpan.FromSeconds(2)); } catch (TimeoutException) { }
                break;
            }
            viewerMutex.Dispose(); viewerMutex = null; Exit(); return true;
        }
        viewerApplication = new ViewerApplication(); await viewerApplication.StartAsync(); return true;
    }
}
