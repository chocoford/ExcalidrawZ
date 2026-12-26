#if DEBUG
using System.Text.Json;
using System.Text.Json.Nodes;
using ExcalidrawZ.Storage.Viewer;
using ExcalidrawZ.Canvas.Bridge;
using ExcalidrawZ.Canvas.Hosting;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;

namespace ExcalidrawZ.App.Diagnostics;

internal static partial class ExternalFileOpenCheck
{
    private static async Task CheckViewerMirrorAsync(Window window, NavigationView sidebar, WebView2 editor,
        WebViewCanvasHost editorHost, string contextId, string directory)
    {
        WebView2 audience = new();
        Grid surfaces = new();
        surfaces.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        surfaces.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        sidebar.Content = null;
        surfaces.Children.Add(editor); surfaces.Children.Add(audience); Grid.SetColumn(audience, 1); sidebar.Content = surfaces;
        sidebar.UpdateLayout();
        using WebViewCanvasHost viewerHost = new(audience);
        ViewerRelayCoordinator relay = new(); string sessionId = relay.SessionId;
        DiagnosticViewerPeer sourcePeer = new(message =>
        {
            if (message.Kind is "start" or "stop") editorHost.Send(BridgeMessage.Create(BridgeEvents.SetViewerTracking, new { sessionId, enabled = message.Kind == "start", streamScene = true }));
            else if (message.Kind == "ack") editorHost.Send(BridgeMessage.Create(BridgeEvents.AcknowledgeViewerScene, message.Payload));
        });
        relay.Audience += message =>
        {
            if (message.Kind == "scene") viewerHost.Send(BridgeMessage.Create(BridgeEvents.UpdateViewer, message.Payload));
            else if (message.Kind == "pointer") viewerHost.Send(BridgeMessage.Create(BridgeEvents.UpdateViewerPointer, message.Payload));
            else if (message.Kind == "options") viewerHost.Send(BridgeMessage.Create(BridgeEvents.SetViewerOptions, new { sessionId,
                followCamera = message.Payload.GetProperty("followCamera").GetBoolean(), pointerVisible = message.Payload.GetProperty("pointerVisible").GetBoolean(), pointerColor = message.Payload.GetProperty("pointerColor").GetString() }));
        };
        JsonElement? lastFrame = null;
        bool forwarding = false;
        int streamedScenes = 0;
        TaskCompletionSource viewerReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
        void ViewerReceive(object? sender, BridgeMessage message)
        {
            if (message.EventName == BridgeEvents.CanvasReady) viewerReady.TrySetResult();
            if (message.EventName == BridgeEvents.ViewerUpdated && message.Payload.TryGetProperty("sequence", out var sequence) && sequence.GetInt64() > 0)
                relay.Acknowledge(message.Payload);
        }
        void Receive(object? sender, BridgeMessage message)
        {
            if (message.EventName == BridgeEvents.ViewerSceneChanged && forwarding)
            { streamedScenes++; relay.Receive(sourcePeer, new("scene", message.Payload)); return; }
            if (message.EventName != BridgeEvents.ViewerStateChanged) return;
            lastFrame = message.Payload.Clone();
            if (forwarding) relay.Receive(sourcePeer, new("pointer", message.Payload));
        }
        editorHost.MessageReceived += Receive;
        viewerHost.MessageReceived += ViewerReceive;
        try
        {
            var originalCamera = await editorHost.Client.RequestAsync(BridgeMessage.Create(BridgeEvents.NavigateCanvas,
                new { contextId, arguments = new { action = "get_camera" } }), BridgeEvents.CanvasNavigated, TimeSpan.FromSeconds(10));
            var movedCamera = await editorHost.Client.RequestAsync(BridgeMessage.Create(BridgeEvents.NavigateCanvas,
                new { contextId, arguments = new { action = "set_camera", camera = new { scrollX = 123, scrollY = 234, zoom = 1.25 }, options = new { animate = false } } }), BridgeEvents.CanvasNavigated, TimeSpan.FromSeconds(10));
            if (Math.Abs(movedCamera.GetProperty("camera").GetProperty("scrollX").GetDouble() - 123) > 0.1)
                throw new InvalidOperationException("The AI navigation bridge did not update the actual core camera.");
            _ = await editorHost.Client.RequestAsync(BridgeMessage.Create(BridgeEvents.NavigateCanvas,
                new { contextId, arguments = new { action = "set_camera", camera = originalCamera.GetProperty("camera"), options = new { animate = false } } }), BridgeEvents.CanvasNavigated, TimeSpan.FromSeconds(10));
            var environment = await CoreWebView2Environment.CreateWithOptionsAsync(null, Path.Combine(directory, "viewer-webview"),
                new CoreWebView2EnvironmentOptions { AdditionalBrowserArguments = "--disable-background-timer-throttling --disable-renderer-backgrounding --disable-backgrounding-occluded-windows" });
            await audience.EnsureCoreWebView2Async(environment);
            await viewerHost.InitializeAsync(Path.Combine(AppContext.BaseDirectory, "CanvasContent"), port: 0, viewer: true);
            await viewerReady.Task.WaitAsync(TimeSpan.FromSeconds(30));
            relay.Receive(sourcePeer, ViewerMessage.Create("hello", new { focusedAt = 1L }));
            void Configure(bool follow = true, bool visible = true, string color = "#ffa8a8") => relay.Receive(sourcePeer,
                ViewerMessage.Create("options", new { followCamera = follow, pointerVisible = visible, pointerColor = color }));
            await EvaluateAsync(editor, "window.excalidrawZHelper._api.updateScene({appState:{scrollX:-30,scrollY:40,zoom:{value:2}},captureUpdate:'NEVER'});true");
            forwarding = true;
            relay.Receive(sourcePeer, ViewerMessage.Create("availability", new { hasDrawing = true, ready = true, contextId }));
            relay.SetAudienceReady(true);
            await WaitForScriptAsync(audience, "window.excalidrawZHelper._api.getSceneElements().length", count => count.GetInt32() == 1, "The initial Viewer scene was not streamed.");
            const string PointerState = "(() => {const s=window.excalidrawZHelper._api.getAppState(),c=s.collaborators.get('excalidrawz-local-viewer-presenter'),p=c?.pointer;return {visible:!!p,x:p?(p.x+s.scrollX)*s.zoom.value+(s.offsetLeft??0):null,y:p?(p.y+s.scrollY)*s.zoom.value+(s.offsetTop??0):null,color:c?.color?.background??null,laser:p?.tool==='laser',button:c?.button??null,laserColor:p?.laserColor??null,customSvg:!!document.querySelector('#excalidrawz-viewer-pointer'),width:innerWidth,height:innerHeight,scrollX:s.scrollX,zoom:s.zoom.value,readOnly:s.viewModeEnabled};})()";
            async Task Move(double x, double y, int buttons = 0)
            {
                lastFrame = null;
                JsonElement offset = await EvaluateAsync(editor, $"(() => {{document.querySelector('canvas.excalidraw__canvas').dispatchEvent(new PointerEvent('pointermove',{{bubbles:true,clientX:{x.ToString(System.Globalization.CultureInfo.InvariantCulture)},clientY:{y.ToString(System.Globalization.CultureInfo.InvariantCulture)},buttons:{buttons}}}));const s=window.excalidrawZHelper._api.getAppState();return {{x:s.offsetLeft??0,y:s.offsetTop??0}};}})()");
                DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(5);
                while (true)
                {
                    if (lastFrame is { } frame && frame.GetProperty("pointer") is { } p &&
                        p.GetProperty("visible").GetBoolean() && p.TryGetProperty("x", out var px))
                    {
                        JsonElement v = frame.GetProperty("viewport");
                        double clientX = (px.GetDouble() + v.GetProperty("scrollX").GetDouble()) * v.GetProperty("zoom").GetDouble() + offset.GetProperty("x").GetDouble();
                        double clientY = (p.GetProperty("y").GetDouble() + v.GetProperty("scrollY").GetDouble()) * v.GetProperty("zoom").GetDouble() + offset.GetProperty("y").GetDouble();
                        if (Math.Abs(clientX - x) < .01 && Math.Abs(clientY - y) < .01) return;
                    }
                    if (DateTimeOffset.UtcNow > deadline) throw new TimeoutException("The editor did not publish the requested pointer position.");
                    await Task.Delay(20);
                }
            }
            async Task VerifyPosition()
            {
                JsonElement frame = lastFrame ?? throw new InvalidOperationException("The editor pointer frame is missing.");
                JsonElement v = frame.GetProperty("viewport"), point = frame.GetProperty("pointer");
                await WaitForScriptAsync(audience, PointerState, state =>
                {
                    if (!state.GetProperty("visible").GetBoolean() || !state.TryGetProperty("x", out var x)) return false;
                    double width = state.GetProperty("width").GetDouble(), height = state.GetProperty("height").GetDouble();
                    double ratio = Math.Min(width / v.GetProperty("width").GetDouble(), height / v.GetProperty("height").GetDouble());
                    double expectedX = (point.GetProperty("x").GetDouble() + v.GetProperty("scrollX").GetDouble()) * v.GetProperty("zoom").GetDouble() * ratio + (width - v.GetProperty("width").GetDouble() * ratio) / 2;
                    double expectedY = (point.GetProperty("y").GetDouble() + v.GetProperty("scrollY").GetDouble()) * v.GetProperty("zoom").GetDouble() * ratio + (height - v.GetProperty("height").GetDouble() * ratio) / 2;
                    return state.GetProperty("readOnly").GetBoolean() && Math.Abs(x.GetDouble() - expectedX) < 1 && Math.Abs(state.GetProperty("y").GetDouble() - expectedY) < 1;
                }, "The Viewer pointer did not match its scaled/letterboxed source viewport.");
            }
            await Move(120, 170); await VerifyPosition();
            window.AppWindow.Resize(new Windows.Graphics.SizeInt32(1100, 680));
            await Task.Delay(100);
            await Move(150, 190); await VerifyPosition();
            Configure(color: "#a8e2ff");
            await WaitForScriptAsync(audience, PointerState, state => state.GetProperty("color").GetString() == "#a8e2ff", "Viewer pointer color did not update.");
            Configure(visible: false);
            await WaitForScriptAsync(audience, PointerState, state => !state.GetProperty("visible").GetBoolean(), "Viewer pointer visibility did not update.");
            Configure(follow: false);
            await EvaluateAsync(audience, "window.excalidrawZHelper._api.updateScene({appState:{scrollX:77,zoom:{value:1.3}},captureUpdate:'NEVER'});true");
            await EvaluateAsync(editor, "window.excalidrawZHelper._api.updateScene({appState:{scrollX:120,zoom:{value:3}},captureUpdate:'NEVER'});true");
            await Move(125, 175);
            await WaitForScriptAsync(audience, PointerState, state => state.GetProperty("visible").GetBoolean() && Math.Abs(state.GetProperty("scrollX").GetDouble() - 77) < .01 && Math.Abs(state.GetProperty("zoom").GetDouble() - 1.3) < .01,
                "Holding the Viewer camera did not preserve its independent pan and zoom.");
            Configure(); await Move(120, 160); await VerifyPosition();
            await EvaluateAsync(editor, "window.excalidrawZHelper._api.setActiveTool({type:'laser'});true");
            await Move(120, 160, 1); await Task.Delay(50); await Move(150, 185, 1);
            await WaitForScriptAsync(audience, PointerState, state => state.GetProperty("laser").GetBoolean() && state.GetProperty("button").GetString() == "down" && !state.GetProperty("customSvg").GetBoolean(),
                "The Viewer did not use the core's native collaborator laser.");
            await Move(150, 185, 0);
            await WaitForScriptAsync(audience, PointerState, state => state.GetProperty("button").GetString() == "up", "The Viewer did not release the core laser trail.");
            await EvaluateAsync(editor, "document.querySelector('canvas.excalidraw__canvas').dispatchEvent(new PointerEvent('pointerout',{bubbles:true,relatedTarget:document.body}));true");
            await WaitForScriptAsync(audience, PointerState, state => !state.GetProperty("visible").GetBoolean(), "Leaving the canvas left a stale Viewer cursor.");
            await Move(150, 185);
            await VerifyPosition();
            JsonElement before = await EvaluateAsync(audience, PointerState);
            viewerHost.Send(BridgeMessage.Create(BridgeEvents.UpdateViewerPointer, new { sessionId = "old-session", contextId,
                viewport = new { }, pointer = new { visible = true, x = 10000, y = 10000 } }));
            await Task.Delay(60);
            JsonElement after = await EvaluateAsync(audience, PointerState);
            if (before.GetProperty("x").GetDouble() != after.GetProperty("x").GetDouble()) throw new InvalidOperationException("A stale Viewer session moved the pointer.");
            JsonElement count = await EvaluateAsync(audience, "window.excalidrawZHelper._api.getSceneElements().length");
            if (count.GetInt32() != 1) throw new InvalidOperationException("Viewer pointer updates changed the drawing's elements.");
            int baseline = streamedScenes;
            for (int i = 1; i <= 12; i++)
            {
                await EvaluateAsync(editor, $"(() => {{ const api=window.excalidrawZHelper._api;api.updateScene({{elements:api.getSceneElements().map(e=>({{...e,x:{30 + i},version:e.version+1,versionNonce:{100 + i}}})),captureUpdate:'NEVER'}});return true; }})()");
                await Task.Delay(20);
            }
            await WaitForScriptAsync(audience, "window.excalidrawZHelper._api.getSceneElements()[0].x", value => value.GetDouble() == 42, "Scene changes did not stream to the Viewer.");
            if (streamedScenes <= baseline + 1) throw new InvalidOperationException("The Viewer did not publish incremental scene frames.");
            // Restore the source so the existing independent-window checks retain their fixture.
            await EvaluateAsync(editor, "(() => {const api=window.excalidrawZHelper._api;api.updateScene({elements:api.getSceneElements().map(e=>({...e,x:30,version:e.version+1})),captureUpdate:'NEVER'});return true;})()");
            await WaitForScriptAsync(audience, "window.excalidrawZHelper._api.getSceneElements()[0].x", value => value.GetDouble() == 30, "The restored fixture was not mirrored.");
            DiagnosticViewerPeer secondPeer = new(_ => { }); string secondContext = Guid.NewGuid().ToString();
            relay.Receive(secondPeer, ViewerMessage.Create("hello", new { focusedAt = 2L }));
            relay.Receive(secondPeer, ViewerMessage.Create("availability", new { hasDrawing = true, ready = true, contextId = secondContext }));
            JsonElement currentScene = await EvaluateAsync(editor, "(() => {const a=window.excalidrawZHelper._api,s=a.getAppState(),elements=a.getSceneElements().map(e=>({...e,x:500}));return {width:s.width,height:s.height,scrollX:s.scrollX,scrollY:s.scrollY,zoom:s.zoom.value,scene:{reset:true,elements,elementIds:elements.map(e=>e.id),files:a.getFiles(),appState:{theme:s.theme,viewBackgroundColor:s.viewBackgroundColor}}};})()");
            JsonObject secondFrame = JsonNode.Parse(currentScene.GetRawText())!.AsObject(); secondFrame["sessionId"] = sessionId; secondFrame["contextId"] = secondContext; secondFrame["sequence"] = 1;
            relay.Receive(secondPeer, new("scene", JsonSerializer.SerializeToElement(secondFrame)));
            await WaitForScriptAsync(audience, "window.excalidrawZHelper._api.getSceneElements()[0].x", value => value.GetDouble() == 500, "Viewer did not follow a different editor through the production relay.");
            relay.Disconnect(secondPeer);
            await WaitForScriptAsync(audience, "window.excalidrawZHelper._api.getSceneElements()[0].x", value => value.GetDouble() == 30, "Viewer did not fall back to the surviving editor after disconnection.");
        }
        finally
        {
            editorHost.MessageReceived -= Receive;
            viewerHost.MessageReceived -= ViewerReceive;
            editorHost.Send(BridgeMessage.Create(BridgeEvents.SetViewerTracking, new { sessionId, enabled = false }));
            audience.Close(); sidebar.Content = null; surfaces.Children.Clear(); sidebar.Content = editor;
        }
    }

    private sealed class DiagnosticViewerPeer(Action<ViewerMessage> receive) : IViewerPeer
    { public bool Send(ViewerMessage message) { receive(message); return true; } }

    private static async Task<JsonElement> EvaluateAsync(WebView2 view, string script)
    {
        string json = await view.CoreWebView2.ExecuteScriptAsync(script);
        using JsonDocument result = JsonDocument.Parse(json);
        return result.RootElement.Clone();
    }

    private static async Task WaitForScriptAsync(WebView2 view, string script, Func<JsonElement, bool> predicate, string error)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        while (DateTimeOffset.UtcNow < deadline)
        {
            JsonElement result = await EvaluateAsync(view, script);
            if (predicate(result)) return;
            await Task.Delay(25);
        }
        throw new TimeoutException(error);
    }
}
#endif
