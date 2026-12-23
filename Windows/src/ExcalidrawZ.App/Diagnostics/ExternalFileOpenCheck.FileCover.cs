#if DEBUG
using ExcalidrawZ.App.ViewModels;
using ExcalidrawZ.App.Views;
using ExcalidrawZ.Canvas.Hosting;
using ExcalidrawZ.Storage.Documents;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;

namespace ExcalidrawZ.App.Diagnostics;

internal static partial class ExternalFileOpenCheck
{
    private static async Task CheckSlowFileCoverAsync(WebViewCanvasHost host, WebView2 view, Grid content, string path, string fileId)
    {
        SidebarDocumentItem document = SidebarDocumentItem.FromPath(path);
        BitmapImage retained = new();
        document.TrySetCover(retained, "light", document.CoverRevision);
        long revision = document.InvalidateCover();
        FileHomeItemView card = new() { Document = document, Opacity = 0 };
        content.Children.Add(card);
        await view.CoreWebView2.ExecuteScriptAsync("""
            (() => {
              const helper = window.excalidrawZHelper;
              const exportViewport = helper.exportViewportToBlob;
              helper.exportViewportToBlob = async (...args) => {
                await new Promise(resolve => setTimeout(resolve, 650));
                return exportViewport.apply(helper, args);
              };
            })()
            """);

        Task<MainWindow.FileCoverImage?> request = MainWindow.RequestCurrentFileViewportAsync(host.Client, fileId, "light", CancellationToken.None);
        await Task.Delay(250);
        if (request.IsCompleted || view.Opacity == 0) throw new InvalidOperationException("The editor did not wait for the delayed cover.");

        MainWindow.FileCoverImage? current = await request.WaitAsync(TimeSpan.FromSeconds(10));
        if (current is null || current.Image.PixelWidth <= 0 || current.Image.PixelHeight <= 0 ||
            !document.TrySetCover(current.Image, "light", revision, supersedePendingRenders: true))
            throw new InvalidOperationException("The cover was unavailable when leaving the editor.");
        view.Opacity = 0;
        card.Opacity = 1;
        Image displayed = ((Grid)card.TransitionSource).Children.OfType<Image>().Single();
        if (!ReferenceEquals(displayed.Source, current.Image))
            throw new InvalidOperationException("The FileItem did not display the replacement cover.");

        string directory = Path.Combine(Path.GetDirectoryName(path)!, "covers");
        string version = (await DocumentFileAccess.ReadAsync(path)).Version;
        await new FileCoverDiskCache(directory).StoreAsync(fileId, path, "light", version, current.Png);
        byte[]? png = await new FileCoverDiskCache(directory).LoadAsync(fileId, "light", version);
        if (png is null || await MainWindow.TryDecodeCachedFileCoverAsync(png) is not { } restored ||
            restored.PixelWidth != current.Image.PixelWidth || restored.PixelHeight != current.Image.PixelHeight)
            throw new InvalidOperationException("A new cache instance could not restore the viewport cover.");

        long publishedRevision = document.CoverRevision;
        DateTime savedAt = File.GetLastWriteTimeUtc(path);
        document.RefreshAfterSave(invalidateCover: false);
        document.RefreshFromFolderScan(savedAt);
        if (document.CoverRevision != publishedRevision || document.CoverTheme != "light")
            throw new InvalidOperationException("A linked folder refresh invalidated the cover for an already recorded save.");
        document.RefreshFromFolderScan(savedAt.AddSeconds(1));
        if (document.CoverRevision == publishedRevision || document.CoverTheme is not null)
            throw new InvalidOperationException("A linked folder refresh did not invalidate a genuinely changed drawing.");
    }
}
#endif
