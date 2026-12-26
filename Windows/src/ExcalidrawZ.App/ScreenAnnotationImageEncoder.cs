using ExcalidrawZ.Domain.Preferences;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace ExcalidrawZ.App;

internal sealed record ScreenAnnotationImage(byte[] Bytes, uint Width, uint Height, string MimeType);

internal static class ScreenAnnotationImageEncoder
{
    internal static async Task<ScreenAnnotationImage> EncodeAsync(byte[] source, string format, string quality,
        double logicalWidth, double logicalHeight, CancellationToken token)
    {
        using InMemoryRandomAccessStream input = new();
        using (DataWriter writer = new(input.GetOutputStreamAt(0))) { writer.WriteBytes(source); await writer.StoreAsync().AsTask(token); writer.DetachStream(); }
        input.Seek(0);
        BitmapDecoder decoder = await BitmapDecoder.CreateAsync(input).AsTask(token);
        double scale = ScreenAnnotationImagePolicy.Scale(decoder.PixelWidth, decoder.PixelHeight, logicalWidth, logicalHeight, quality);
        uint width = Math.Max(1, (uint)Math.Round(decoder.PixelWidth * scale)), height = Math.Max(1, (uint)Math.Round(decoder.PixelHeight * scale));
        bool jpeg = format == "jpeg";
        if (!jpeg && scale >= 0.999) return new(source, decoder.PixelWidth, decoder.PixelHeight, "image/png");
        var pixels = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore,
            new BitmapTransform { ScaledWidth = width, ScaledHeight = height, InterpolationMode = BitmapInterpolationMode.Fant },
            ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.ColorManageToSRgb).AsTask(token);
        using InMemoryRandomAccessStream output = new();
        BitmapPropertySet settings = new();
        if (jpeg) settings.Add("ImageQuality", new BitmapTypedValue((float)ScreenAnnotationImagePolicy.JpegCompression(quality), Windows.Foundation.PropertyType.Single));
        BitmapEncoder encoder = await BitmapEncoder.CreateAsync(jpeg ? BitmapEncoder.JpegEncoderId : BitmapEncoder.PngEncoderId, output, settings).AsTask(token);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, width, height, 96, 96, pixels.DetachPixelData());
        await encoder.FlushAsync().AsTask(token);
        output.Seek(0); byte[] bytes = new byte[checked((int)output.Size)];
        using var reader = output.AsStreamForRead(); await reader.ReadExactlyAsync(bytes, token);
        return new(bytes, width, height, jpeg ? "image/jpeg" : "image/png");
    }
}
