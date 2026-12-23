using System.Text.Json.Nodes;
using ExcalidrawZ.Canvas.Bridge;
using ExcalidrawZ.Canvas.Hosting;
using ExcalidrawZ.Domain.Documents;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ExcalidrawZ.App;

// Matches macOS's independent, 1×1 proposal core. The visible canvas never receives its bridge requests.
internal sealed class AiProposalCanvas : IDisposable
{
    private readonly Panel parent;
    private readonly WebView2 view = new()
    {
        Width = 1, Height = 1, Opacity = 0, IsHitTestVisible = false, IsTabStop = false,
        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
    };
    private readonly WebViewCanvasHost host;
    private readonly string contextId = "proposal-" + Guid.NewGuid().ToString("N");

    private AiProposalCanvas(Panel parent)
    {
        this.parent = parent;
        host = new(view, userDataFolder: AppProfile.WebViewDataPath);
    }

    internal static async Task<AiProposalCanvas> CreateAsync(Panel parent, CancellationToken token)
    {
        AiProposalCanvas canvas = new(parent);
        try
        {
            await canvas.InitializeAsync(token).WaitAsync(TimeSpan.FromSeconds(30), token);
            return canvas;
        }
        catch { canvas.Dispose(); throw; }
    }

    private async Task InitializeAsync(CancellationToken token)
    {
        parent.Children.Add(view);
        await host.InitializeAsync(Path.Combine(AppContext.BaseDirectory, "CanvasContent"), port: 0, language: AppText.CanvasLanguage);
        token.ThrowIfCancellationRequested();
        var scene = JsonNode.Parse(ExcalidrawDocument.CreateEmpty().ToJson());
        await host.Client.RequestAsync(BridgeMessage.Create(BridgeEvents.OpenDocument,
            new { document = scene, fileName = "Proposal", fileId = contextId }),
            BridgeEvents.DocumentLoaded, TimeSpan.FromSeconds(10), token);
    }

    internal async Task<JsonObject> ApplyAsync(JsonArray ops, bool dryRun, CancellationToken token)
    {
        var reply = await host.Client.RequestAsync(BridgeMessage.Create(BridgeEvents.ApplyOperations,
            new { contextId, ops, dryRun }), BridgeEvents.OperationsApplied, TimeSpan.FromSeconds(90), token);
        if (reply.TryGetProperty("error", out var error)) throw new IOException(error.GetString());
        return JsonNode.Parse(reply.GetRawText())!.AsObject();
    }

    internal async Task<JsonObject> NavigateAsync(JsonObject arguments, CancellationToken token)
    {
        var reply = await host.Client.RequestAsync(BridgeMessage.Create(BridgeEvents.NavigateCanvas, new { contextId, arguments }),
            BridgeEvents.CanvasNavigated, TimeSpan.FromSeconds(10), token);
        return JsonNode.Parse(reply.GetRawText())!.AsObject();
    }

    internal async Task<JsonObject> SnapshotAsync(CancellationToken token)
    {
        var reply = await host.Client.RequestAsync(BridgeMessage.Create(BridgeEvents.RequestExport, new { contextId, format = "snapshot" }),
            BridgeEvents.DocumentExport, TimeSpan.FromSeconds(30), token);
        return JsonNode.Parse(reply.GetProperty("document").GetRawText())!.AsObject();
    }

    public void Dispose()
    {
        parent.Children.Remove(view);
        host.Dispose();
        view.Close();
    }
}
