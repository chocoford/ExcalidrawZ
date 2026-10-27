#if WINDOWS
using ExcalidrawZ.Canvas.Bridge;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using Windows.Storage.Streams;

namespace ExcalidrawZ.Canvas.Hosting;

/// <summary>
/// Owns the trusted local WebView2 origin and the versioned native/JavaScript message channel.
/// </summary>
public sealed class WebViewCanvasHost : IDisposable
{
#if DEBUG
    public const int CanvasServerPort = 8486;
#else
    public const int CanvasServerPort = 8487;
#endif

    private readonly WebView2 webView;
    private LocalCanvasServer? localServer;
    private Uri? trustedOrigin;
    private bool isInitialized;
    private bool isDisposed;

    public WebViewCanvasHost(WebView2 webView)
    {
        this.webView = webView ?? throw new ArgumentNullException(nameof(webView));
    }

    public event EventHandler<BridgeMessage>? MessageReceived;

    public event EventHandler<string>? MessageRejected;

    public event EventHandler<Uri>? ExternalNavigationBlocked;

    public async Task InitializeAsync(string contentRoot, int port = CanvasServerPort)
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
        trustedOrigin = serverBaseUri;

        await webView.EnsureCoreWebView2Async();
        ObjectDisposedException.ThrowIf(isDisposed, this);

        CoreWebView2 coreWebView = webView.CoreWebView2;
        coreWebView.Settings.IsWebMessageEnabled = true;
        coreWebView.Settings.AreHostObjectsAllowed = false;
        coreWebView.Settings.IsScriptEnabled = true;
        await coreWebView.AddScriptToExecuteOnDocumentCreatedAsync(CanvasBridgeBootstrap.Script);
        ObjectDisposedException.ThrowIf(isDisposed, this);
#if !DEBUG
        coreWebView.Settings.AreDevToolsEnabled = false;
#endif

        coreWebView.WebMessageReceived += OnWebMessageReceived;
        coreWebView.NavigationStarting += OnNavigationStarting;
        coreWebView.NewWindowRequested += OnNewWindowRequested;

        isInitialized = true;
        webView.Source = new Uri(serverBaseUri, "index.html");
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
        if (!isInitialized || trustedOrigin is null)
        {
            throw new InvalidOperationException("The canvas host has not been initialized.");
        }

        string serializedUsername = System.Text.Json.JsonSerializer.Serialize(username);
        await webView.CoreWebView2.ExecuteScriptAsync(
            $"localStorage.setItem('excalidraw-collab', JSON.stringify({{ username: {serializedUsername} }}));");
        webView.Source = new Uri(
            trustedOrigin,
            $"index.html#room={Uri.EscapeDataString(roomId).Replace("%2C", ",", StringComparison.OrdinalIgnoreCase)}");
    }

    public void Dispose()
    {
        if (isDisposed)
        {
            return;
        }
        isDisposed = true;
        if (webView.CoreWebView2 is { } coreWebView)
        {
            coreWebView.WebMessageReceived -= OnWebMessageReceived;
            coreWebView.NavigationStarting -= OnNavigationStarting;
            coreWebView.NewWindowRequested -= OnNewWindowRequested;
        }
        localServer?.Dispose();
        localServer = null;
        trustedOrigin = null;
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

        BridgeParseResult result = BridgeJsonCodec.Deserialize(
            args.WebMessageAsJson,
            BridgeDirection.JavaScriptToNative);

        if (!result.IsSuccess || result.Message is null)
        {
            MessageRejected?.Invoke(this, result.Error ?? "Rejected an unknown bridge message.");
            return;
        }

        MessageReceived?.Invoke(this, result.Message);
    }

    private void OnNavigationStarting(
        CoreWebView2 sender,
        CoreWebView2NavigationStartingEventArgs args)
    {
        if (IsTrustedOrigin(args.Uri) || string.Equals(args.Uri, "about:blank", StringComparison.Ordinal))
        {
            return;
        }

        args.Cancel = true;
        if (Uri.TryCreate(args.Uri, UriKind.Absolute, out Uri? uri))
        {
            ExternalNavigationBlocked?.Invoke(this, uri);
        }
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
        return trustedOrigin is not null &&
            Uri.TryCreate(source, UriKind.Absolute, out Uri? uri) &&
            string.Equals(uri.Scheme, trustedOrigin.Scheme, StringComparison.Ordinal) &&
            string.Equals(uri.Host, trustedOrigin.Host, StringComparison.Ordinal) &&
            uri.Port == trustedOrigin.Port;
    }
}
#endif
