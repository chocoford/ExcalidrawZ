#if DEBUG
using ExcalidrawZ.Canvas.Bridge;
using ExcalidrawZ.Canvas.Hosting;
using ExcalidrawZ.Domain.Documents;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace ExcalidrawZ.App.Diagnostics;

internal static partial class ExternalFileOpenCheck
{
    private static async Task CheckHistoryThumbnailAsync(WebViewCanvasHost host, ExcalidrawDocument drawing)
    {
        var document = new
        {
            elements = drawing.Root.GetProperty("elements"),
            files = drawing.Root.GetProperty("files"),
            appState = new { width = 1024, height = 640, scrollX = 60, scrollY = 30, zoom = new { value = 1.5 } },
        };
        var preview = await host.Client.RequestAsync(BridgeMessage.Create(BridgeEvents.RequestPreview,
            new { document, theme = "light", fitToElements = false, maxViewportEdge = 256 }),
            BridgeEvents.DocumentPreview, TimeSpan.FromSeconds(20));

        using InMemoryRandomAccessStream stream = new();
        using (DataWriter writer = new(stream.GetOutputStreamAt(0)))
        {
            writer.WriteBytes(Convert.FromBase64String(preview.GetProperty("blobData").GetString()!));
            await writer.StoreAsync();
            writer.DetachStream();
        }
        stream.Seek(0);
        BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream);
        byte[] pixels = (await decoder.GetPixelDataAsync()).DetachPixelData();
        if (decoder.PixelWidth != 256 || decoder.PixelHeight != 160 ||
            !Enumerable.Range(1, pixels.Length / 4 - 1).Any(index => !pixels.AsSpan(index * 4, 4).SequenceEqual(pixels.AsSpan(0, 4))))
            throw new InvalidOperationException("The canvas did not render the drawing at history thumbnail size.");
    }
}
#endif
