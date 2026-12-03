#if DEBUG
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace ExcalidrawZ.App.Diagnostics;

internal static partial class NativeParityCheck
{
    // Renders only this diagnostic's synthetic visual tree, never the desktop.
    private static Task RenderAiSettingsAsync(Grid root, string name) => RenderSettingsPageAsync(root, $"AI-settings-{name}-dark.png");
    private static async Task RenderSettingsPageAsync(Grid root, string fileName)
    {
        Border background = (Border)XamlReader.Load("<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Background='{ThemeResource LayerFillColorDefaultBrush}'/>");
        root.Children.Insert(0, background); await Layout(root);
        // Native item entrance transitions otherwise capture shifted/faded first frames.
        await Task.Delay(500); await Layout(root);
        try
        {
            await RenderNativeVisualAsync(root, fileName);
        }
        finally { root.Children.Remove(background); }
    }

    private static async Task RenderNativeVisualAsync(UIElement visual, string fileName)
    {
        RenderTargetBitmap bitmap = new(); await bitmap.RenderAsync(visual).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        var buffer = await bitmap.GetPixelsAsync();
        byte[] pixels = new byte[buffer.Length]; using (var reader = DataReader.FromBuffer(buffer)) reader.ReadBytes(pixels);
        using InMemoryRandomAccessStream stream = new();
        BitmapEncoder encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, pixels); await encoder.FlushAsync();
        stream.Seek(0); byte[] png = new byte[stream.Size]; using (DataReader reader = new(stream)) { await reader.LoadAsync((uint)png.Length); reader.ReadBytes(png); }
        await File.WriteAllBytesAsync(Path.Combine(AppContext.BaseDirectory, fileName), png);
    }
}
#endif
