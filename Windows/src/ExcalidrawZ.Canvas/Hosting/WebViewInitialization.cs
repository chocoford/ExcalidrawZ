#if WINDOWS
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;

namespace ExcalidrawZ.Canvas.Hosting;

public static class WebViewInitialization
{
    public static async Task<CoreWebView2> EnsureAsync(WebView2 view, string? userDataFolder)
    {
        if (view.CoreWebView2 is { } existing) return existing;

        if (userDataFolder is null)
        {
            await view.EnsureCoreWebView2Async();
        }
        else
        {
            // Unpackaged installations can live in a directory writable only by administrators.
            CoreWebView2Environment environment = await CoreWebView2Environment.CreateWithOptionsAsync(
                null, userDataFolder, new CoreWebView2EnvironmentOptions());
            await view.EnsureCoreWebView2Async(environment);
        }

        return view.CoreWebView2 ?? throw new InvalidOperationException("WebView2 could not initialize its browser instance.");
    }
}
#endif
