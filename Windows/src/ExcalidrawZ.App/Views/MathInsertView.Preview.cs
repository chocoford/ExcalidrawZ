using System.Text.Json;
using System.Text.Json.Nodes;
using ExcalidrawZ.Canvas.Bridge;
using ExcalidrawZ.Canvas.Hosting;
using Microsoft.UI.Xaml.Media.Imaging;

namespace ExcalidrawZ.App.Views;

public sealed partial class MathInsertView
{
    private readonly SemaphoreSlim rendererGate = new(1, 1);
    private readonly TaskCompletionSource rendererReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private WebViewCanvasHost? rendererHost;
    private Task? rendererInitialization;
    private bool rendererTimedOut;

    private async Task InitializeRendererAsync()
    {
        rendererHost = new WebViewCanvasHost(RendererWebView, userDataFolder: AppProfile.WebViewDataPath);
        rendererHost.MessageReceived += Renderer_MessageReceived;
        rendererHost.MessageRejected += Renderer_MessageRejected;
        // Preview scene and storage never share the active drawing's loopback origin.
        await rendererHost.InitializeAsync(Path.Combine(AppContext.BaseDirectory, "CanvasContent"), port: 0, language: AppText.CanvasLanguage);
        await rendererReady.Task.WaitAsync(TimeSpan.FromSeconds(45), lifetime.Token);
    }

    private async Task<(BitmapImage Image, JsonObject Math)> RenderMathAsync(JsonObject request, CancellationToken token)
    {
        await rendererGate.WaitAsync(token);
        try
        {
            if (rendererTimedOut) throw new InvalidOperationException(AppText.Get("PreviewTimedOutCloseAnd_a0687b4"));
            rendererInitialization ??= InitializeRendererAsync();
            await rendererInitialization.WaitAsync(token);
            token.ThrowIfCancellationRequested();
            BridgeMessage message = BridgeMessage.Create(BridgeEvents.RequestMathPreview, request);
            // Serialize conversions, even when an obsolete result is discarded.
            JsonElement result = await rendererHost!.Client.RequestAsync(message, BridgeEvents.MathPreview, TimeSpan.FromSeconds(45), lifetime.Token);
            token.ThrowIfCancellationRequested();
            byte[] png = Convert.FromBase64String(result.GetProperty("blobData").GetString()!);
            using MemoryStream stream = new(png, writable: false);
            using var randomAccess = stream.AsRandomAccessStream();
            BitmapImage image = new();
            await image.SetSourceAsync(randomAccess).AsTask(token);
            token.ThrowIfCancellationRequested();
            if (image.PixelWidth == 0 || image.PixelHeight == 0) throw new InvalidDataException("The math preview image could not be decoded.");
            return (image, JsonNode.Parse(result.GetProperty("math").GetRawText())!.AsObject());
        }
        catch (TimeoutException)
        {
            rendererTimedOut = true;
            throw new InvalidOperationException(AppText.Get("PreviewTimedOutCloseAnd_a0687b4"));
        }
        finally { rendererGate.Release(); }
    }

    private void Renderer_MessageReceived(object? sender, BridgeMessage message)
    {
        if (message.EventName == BridgeEvents.CanvasReady) { rendererReady.TrySetResult(); return; }
    }
    private void Renderer_MessageRejected(object? sender, string message)
    {
        rendererHost?.Client.FailPending(new InvalidOperationException(message));
    }
    private async Task CloseRendererAsync()
    {
        if (rendererInitialization is not null)
        {
            try { await rendererInitialization; }
            catch (Exception) when (lifetime.IsCancellationRequested) { }
        }
        if (rendererHost is not null)
        {
            rendererHost.MessageReceived -= Renderer_MessageReceived;
            rendererHost.MessageRejected -= Renderer_MessageRejected;
            rendererHost.Dispose();
            rendererHost = null;
        }
        RendererWebView.Close();
        rendererGate.Dispose();
    }
}
