#if WINDOWS
using ExcalidrawZ.Canvas.Bridge;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using Windows.Storage.Streams;

namespace ExcalidrawZ.Canvas.Hosting;

/// <summary>
/// Hosts local drawings and the configured cloud collaboration page with a versioned message channel.
/// </summary>
public sealed class WebViewCanvasHost : IDisposable
{
#if DEBUG
    public const int CanvasServerPort = 8486;
#else
    public const int CanvasServerPort = 8487;
#endif

    private readonly WebView2 webView;
    private readonly Func<Uri>? collaborationPageProvider;
    private readonly string? userDataFolder;
    private readonly List<IRandomAccessStream> nativeAssetStreams = [];
    private string? canvasContentRoot;
    private LocalCanvasServer? localServer;
    private Uri? localPage;
    private string? collaborationProfileScriptId;
    private bool isInitialized;
    private bool isDisposed;
    private CanvasDocumentNavigation? documentNavigation;
    private TaskCompletionSource? navigationReady;

    public WebViewCanvasHost(WebView2 webView, Func<Uri>? collaborationPageProvider = null, string? userDataFolder = null)
    {
        this.webView = webView ?? throw new ArgumentNullException(nameof(webView));
        this.collaborationPageProvider = collaborationPageProvider;
        this.userDataFolder = userDataFolder;
        Client = new CanvasClient(Send);
    }

    public bool IsCollaborationPage { get; private set; }

    public CanvasClient Client { get; }

    public event EventHandler<BridgeMessage>? MessageReceived;

    public event EventHandler<string>? MessageRejected;

    public event EventHandler<Uri>? ExternalNavigationBlocked;

    public event EventHandler? ProcessFailed;

    public async Task InitializeAsync(string contentRoot, int port = CanvasServerPort, bool screenAnnotation = false, bool viewer = false,
        string? language = null)
    {
        ObjectDisposedException.ThrowIf(isDisposed, this);
        if (isInitialized)
        {
            return;
        }

        string fullContentRoot = Path.GetFullPath(contentRoot);
        localServer = new LocalCanvasServer(fullContentRoot, port);
        localServer.Start();
        Uri serverBaseUri = localServer.BaseUri ??
            throw new InvalidOperationException("The local canvas server did not provide an origin.");
        List<string> query = [];
        if (screenAnnotation) query.Add("screenAnnotation=1");
        else if (viewer) query.Add("viewer=1");
        if (!string.IsNullOrEmpty(language)) query.Add("lng=" + Uri.EscapeDataString(language));
        var index = new UriBuilder(new Uri(serverBaseUri, "index.html")) { Query = string.Join('&', query) };
        localPage = index.Uri;

        await InitializeCoreAsync(fullContentRoot);
        await NavigateAsync(localPage, roomId: null);
    }

    // Room surfaces share the installed assets, but never start another local server
    // or navigate through the local editor before joining the cloud room.
    public async Task InitializeRoomAsync(string contentRoot, string roomId, string username)
    {
        ObjectDisposedException.ThrowIf(isDisposed, this);
        await InitializeCoreAsync(Path.GetFullPath(contentRoot));
        await NavigateToRoomAsync(roomId, username);
    }

    private async Task InitializeCoreAsync(string contentRoot)
    {
        if (isInitialized) return;
        canvasContentRoot = contentRoot;

        CoreWebView2 coreWebView = await WebViewInitialization.EnsureAsync(webView, userDataFolder);
        ObjectDisposedException.ThrowIf(isDisposed, this);

        coreWebView.Settings.IsWebMessageEnabled = true;
        coreWebView.Settings.AreHostObjectsAllowed = false;
        coreWebView.Settings.IsScriptEnabled = true;
        coreWebView.AddWebResourceRequestedFilter("*://*/native/*", CoreWebView2WebResourceContext.Script);
        coreWebView.WebResourceRequested += OnNativeAssetRequested;
        await coreWebView.AddScriptToExecuteOnDocumentCreatedAsync(CanvasBridgeBootstrap.Script);
        ObjectDisposedException.ThrowIf(isDisposed, this);
#if !DEBUG
        coreWebView.Settings.AreDevToolsEnabled = false;
#endif

        coreWebView.WebMessageReceived += OnWebMessageReceived;
        coreWebView.NavigationStarting += OnNavigationStarting;
        coreWebView.NavigationCompleted += OnNavigationCompleted;
        coreWebView.NewWindowRequested += OnNewWindowRequested;
        coreWebView.ProcessFailed += OnProcessFailed;

        isInitialized = true;
    }

    public void Send(BridgeMessage message)
    {
        if (!isInitialized)
        {
            throw new InvalidOperationException("The canvas host has not been initialized.");
        }

        string json = BridgeJsonCodec.Serialize(message, BridgeDirection.NativeToJavaScript);
        webView.CoreWebView2.PostWebMessageAsJson(json);
    }

    public async Task<byte[]?> CapturePreviewAsync()
    {
        if (!isInitialized || webView.CoreWebView2 is null)
        {
            return null;
        }

        using InMemoryRandomAccessStream stream = new();
        await webView.CoreWebView2.CapturePreviewAsync(
            CoreWebView2CapturePreviewImageFormat.Png,
            stream);
        if (stream.Size == 0 || stream.Size > int.MaxValue)
        {
            return null;
        }

        using DataReader reader = new(stream.GetInputStreamAt(0));
        await reader.LoadAsync((uint)stream.Size);
        byte[] bytes = new byte[(int)stream.Size];
        reader.ReadBytes(bytes);
        return bytes;
    }

    public async Task NavigateToRoomAsync(string roomId, string username)
    {
        EnsureInitialized();
        Uri page = collaborationPageProvider?.Invoke() ??
            throw new InvalidOperationException("The collaboration page address is missing from this build’s configuration.");
        string origin = System.Text.Json.JsonSerializer.Serialize(page.GetLeftPart(UriPartial.Authority));
        string serializedUsername = System.Text.Json.JsonSerializer.Serialize(username);
        RemoveCollaborationProfileScript();
        collaborationProfileScriptId = await webView.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync($$"""
            if (location.origin === {{origin}}) {
              let profile = {};
              try { profile = JSON.parse(localStorage.getItem('excalidraw-collab')) || {}; } catch {}
              localStorage.setItem('excalidraw-collab', JSON.stringify({ ...profile, username: {{serializedUsername}} }));
            }
            """);
        ObjectDisposedException.ThrowIf(isDisposed, this);
        await NavigateAsync(page, roomId);
    }

    public Task NavigateToEditorAsync()
    {
        EnsureInitialized();
        if (localPage is null) throw new InvalidOperationException("This surface hosts a collaboration room.");
        RemoveCollaborationProfileScript();
        return NavigateAsync(localPage!, roomId: null);
    }

    private void EnsureInitialized()
    {
        ObjectDisposedException.ThrowIf(isDisposed, this);
        if (!isInitialized)
            throw new InvalidOperationException("The canvas host has not been initialized.");
    }

    public void UpdateCollaborationUsername(string username)
    {
        EnsureInitialized();
        if (IsCollaborationPage)
            Send(BridgeMessage.Create(BridgeEvents.SetCollaborationProfile, new { username }));
    }

    private void RemoveCollaborationProfileScript()
    {
        if (collaborationProfileScriptId is not { } id) return;
        webView.CoreWebView2.RemoveScriptToExecuteOnDocumentCreated(id);
        collaborationProfileScriptId = null;
    }

    private async Task NavigateAsync(Uri page, string? roomId)
    {
        navigationReady?.TrySetCanceled();
        TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        navigationReady = ready;
        documentNavigation = new CanvasDocumentNavigation(page, roomId);
        IsCollaborationPage = roomId is not null;
        try
        {
            webView.Source = documentNavigation.DocumentUri;
            // A successful HTTP navigation alone does not mean the canvas runtime can render or receive tools.
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(30));
        }
        catch (TimeoutException exception)
        {
            throw new IOException("The canvas did not finish starting. Try opening it again.", exception);
        }
        finally { if (ReferenceEquals(navigationReady, ready)) navigationReady = null; }
    }

    public void Dispose()
    {
        if (isDisposed)
        {
            return;
        }
        isDisposed = true;
        Client.Dispose();
        navigationReady?.TrySetCanceled();
        navigationReady = null;
        if (webView.CoreWebView2 is { } coreWebView)
        {
            RemoveCollaborationProfileScript();
            coreWebView.WebResourceRequested -= OnNativeAssetRequested;
            coreWebView.WebMessageReceived -= OnWebMessageReceived;
            coreWebView.NavigationStarting -= OnNavigationStarting;
            coreWebView.NavigationCompleted -= OnNavigationCompleted;
            coreWebView.NewWindowRequested -= OnNewWindowRequested;
            coreWebView.ProcessFailed -= OnProcessFailed;
        }
        localServer?.Dispose();
        ClearNativeAssetStreams();
        localServer = null;
        localPage = null;
        isInitialized = false;
        GC.SuppressFinalize(this);
    }

    private void OnWebMessageReceived(
        CoreWebView2 sender,
        CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (!IsTrustedOrigin(args.Source))
        {
            MessageRejected?.Invoke(this, $"Rejected bridge message from '{args.Source}'.");
            return;
        }
        // Late messages from the previous editor/room must not release this room's loading state.
        if (documentNavigation?.MatchesSource(args.Source) != true) return;

        BridgeParseResult result = BridgeJsonCodec.Deserialize(
            args.WebMessageAsJson,
            BridgeDirection.JavaScriptToNative);

        if (!result.IsSuccess || result.Message is null)
        {
            MessageRejected?.Invoke(this, result.Error ?? "Rejected an unknown bridge message.");
            return;
        }

        if (!Client.TryHandleReply(result.Message)) MessageReceived?.Invoke(this, result.Message);
        if (result.Message.EventName == BridgeEvents.CanvasReady) navigationReady?.TrySetResult();
    }

    private void OnNavigationStarting(
        CoreWebView2 sender,
        CoreWebView2NavigationStartingEventArgs args)
    {
        if (IsTrustedOrigin(args.Uri) || string.Equals(args.Uri, "about:blank", StringComparison.Ordinal))
        {
            if (documentNavigation?.TryStart(args.Uri, args.NavigationId) == true) ClearNativeAssetStreams();
            return;
        }

        args.Cancel = true;
        if (Uri.TryCreate(args.Uri, UriKind.Absolute, out Uri? uri))
        {
            ExternalNavigationBlocked?.Invoke(this, uri);
        }
    }

    private void OnNativeAssetRequested(CoreWebView2 sender, CoreWebView2WebResourceRequestedEventArgs args)
    {
        if (!IsCollaborationPage || canvasContentRoot is null || !IsTrustedOrigin(args.Request.Uri) ||
            !Uri.TryCreate(args.Request.Uri, UriKind.Absolute, out Uri? uri)) return;
        string? fileName = uri.AbsolutePath switch
        {
            "/native/math-renderer.js" => "math-renderer.js",
            "/native/mathjax-svg-3.2.2.js" => "mathjax-svg-3.2.2.js",
            "/native/function-plot-1.25.4.js" => "function-plot-1.25.4.js",
            _ => null,
        };
        if (fileName is null) return;
        try
        {
            // Keep Windows' bundled render helpers available without publishing them to the cloud deployment.
            IRandomAccessStream stream = File.OpenRead(Path.Combine(canvasContentRoot, "native", fileName)).AsRandomAccessStream();
            nativeAssetStreams.Add(stream);
            args.Response = sender.Environment.CreateWebResourceResponse(stream, 200, "OK",
                "Content-Type: text/javascript; charset=utf-8\r\nCache-Control: no-store\r\n");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            args.Response = sender.Environment.CreateWebResourceResponse(null, 404, "Not Found", "Content-Type: text/plain\r\n");
        }
    }

    private void ClearNativeAssetStreams()
    {
        foreach (IRandomAccessStream stream in nativeAssetStreams) stream.Dispose();
        nativeAssetStreams.Clear();
    }

    private void OnNavigationCompleted(CoreWebView2 sender, CoreWebView2NavigationCompletedEventArgs args)
    {
        if (!args.IsSuccess && documentNavigation?.IsCurrent(args.NavigationId) == true)
            navigationReady?.TrySetException(new IOException($"The canvas page could not load ({args.WebErrorStatus}). Try opening it again."));
    }

    private void OnProcessFailed(CoreWebView2 sender, CoreWebView2ProcessFailedEventArgs args)
    {
        if (args.ProcessFailedKind is not (CoreWebView2ProcessFailedKind.BrowserProcessExited or
            CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.FrameRenderProcessExited)) return;
        IOException error = new("The canvas process stopped. Open the room again to reconnect.");
        navigationReady?.TrySetException(error);
        Client.FailPending(error);
        ProcessFailed?.Invoke(this, EventArgs.Empty);
    }

    private void OnNewWindowRequested(
        CoreWebView2 sender,
        CoreWebView2NewWindowRequestedEventArgs args)
    {
        args.Handled = true;
        if (Uri.TryCreate(args.Uri, UriKind.Absolute, out Uri? uri))
        {
            ExternalNavigationBlocked?.Invoke(this, uri);
        }
    }

    private bool IsTrustedOrigin(string source)
    {
        return documentNavigation?.IsTrustedOrigin(source) == true;
    }
}
#endif
