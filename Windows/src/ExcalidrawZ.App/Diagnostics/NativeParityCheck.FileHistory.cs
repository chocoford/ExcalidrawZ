#if DEBUG
using ExcalidrawZ.App.Views;
using ExcalidrawZ.Domain.Documents;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using CanvasPanel = Microsoft.UI.Xaml.Controls.Canvas;

namespace ExcalidrawZ.App.Diagnostics;

internal static partial class NativeParityCheck
{
    private static async Task CheckFileHistoryDetailAsync(Grid root)
    {
        var document = ExcalidrawDocument.Parse("""
            {
              "elements": [
                {"type":"rectangle","x":-100,"y":-20,"width":100,"height":80,"strokeColor":"#1e1e1e","backgroundColor":"#c1e0f5","roundness":{"type":3}},
                {"type":"ellipse","x":100,"y":60,"width":100,"height":80,"strokeColor":"#1e1e1e"},
                {"type":"arrow","x":-30,"y":15,"width":100,"height":45,"points":[[0,0],[100,45]],"strokeColor":"#e64980"},
                {"type":"text","x":15,"y":60,"width":100,"height":32,"text":"Saved drawing","fontSize":20,"strokeColor":"#1e1e1e"},
                {"type":"image","x":130,"y":-20,"width":42,"height":42,"fileId":"media"},
                {"type":"rectangle","x":100000,"y":60000,"width":300,"height":300,"isDeleted":true}
              ],
              "appState":{"viewBackgroundColor":"#ffffff","scrollX":4000,"scrollY":8000,"zoom":{"value":4}},
              "files":{"media":{"dataURL":"data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAAAXNSR0IArs4c6QAAAARnQU1BAACxjwv8YQUAAAAJcEhZcwAADsMAAA7DAcdvqGQAAAANSURBVBhXY/i/lOE/AAbvAqQmCdQ0AAAAAElFTkSuQmCC"}}
            }
            """);
        FileHistoryItem item = new(new(Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow, "Drawing",
            FileCheckpointSource.User, null, 0, 5, string.Empty)) { Preview = new BitmapImage() };
        FileHistoryDetailView detail = new(item, 320, root.RequestedTheme);
        root.Children.Clear();
        root.Children.Add(detail);
        await Layout(root);
        Check(!Descendants<ProgressRing>(detail).Any() && !Descendants<Image>(detail).Any(),
            "History detail must open directly on the native scene surface.");
        await detail.ShowPreviewAsync(document, CancellationToken.None);
        await Layout(root);
        FileHistoryScenePreview preview = Descendants<FileHistoryScenePreview>(detail).Single();
        var scene = (CanvasPanel)preview.Children.Single();
        Check(scene.Children.Count == 5 && Math.Abs(scene.Width - 320) < .01 && Math.Abs(scene.Height - 320d * 160 / 300) < .01,
            "The native preview must fit saved drawing bounds, excluding deleted elements and viewport state.");
        Check(Descendants<Polyline>(scene).Count() == 2 && Descendants<TextBlock>(scene).Any(text => text.Text == "Saved drawing") &&
            Descendants<Image>(scene).Single().Source is SoftwareBitmapSource, "The native preview must draw the saved arrow, text, and image.");
        if (root.RequestedTheme == ElementTheme.Dark)
            await RenderNativeVisualAsync(preview, "File-history-detail-dark.png");
    }
}
#endif
