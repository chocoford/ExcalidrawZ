using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Storage.Documents;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace ExcalidrawZ.App;

internal static class ExternalImageDocument
{
    internal static async Task<ExcalidrawDocument> ReadAsync(string path, CancellationToken token = default)
    {
        if (new FileInfo(path).Length > 32 * 1024 * 1024) throw new IOException(AppText.Get("ChooseAnImageNoLarger_8bb24a4"));
        byte[] bytes = await File.ReadAllBytesAsync(path, token);
        string extension = Path.GetExtension(path).ToLowerInvariant();
        if (DrawingSceneImporter.ReadEmbeddedImage(bytes, extension) is { } embedded) return embedded;
        if (extension == ".svg")
        {
            using var input = new MemoryStream(bytes);
            using var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 32 * 1024 * 1024 });
            XElement root = XDocument.Load(reader).Root ?? throw new InvalidDataException("The SVG is empty.");
            if (root.Name.LocalName != "svg") throw new InvalidDataException("This is not an SVG image.");
            string[] box = ((string?)root.Attribute("viewBox") ?? "").Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);
            double width = SvgLength((string?)root.Attribute("width")), height = SvgLength((string?)root.Attribute("height"));
            if (box.Length == 4 && double.TryParse(box[2], CultureInfo.InvariantCulture, out double boxWidth) && double.TryParse(box[3], CultureInfo.InvariantCulture, out double boxHeight) && boxWidth > 0 && boxHeight > 0)
            { if (width <= 0 && height > 0) width = height * boxWidth / boxHeight; if (height <= 0 && width > 0) height = width * boxHeight / boxWidth; if (width <= 0) width = boxWidth; if (height <= 0) height = boxHeight; }
            return ImageDrawingFactory.Create(bytes, Dimension(width > 0 ? width : 300), Dimension(height > 0 ? height : 150), mimeType: "image/svg+xml");
        }
        using InMemoryRandomAccessStream stream = new();
        using (DataWriter writer = new(stream.GetOutputStreamAt(0))) { writer.WriteBytes(bytes); await writer.StoreAsync().AsTask(token); writer.DetachStream(); }
        stream.Seek(0);
        BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream).AsTask(token);
        if ((long)decoder.PixelWidth * decoder.PixelHeight > 64_000_000) throw new InvalidDataException("The image is too large to open.");
        if (extension is ".png" or ".jpg" or ".jpeg")
            return ImageDrawingFactory.Create(bytes, decoder.PixelWidth, decoder.PixelHeight, mimeType: extension == ".png" ? "image/png" : "image/jpeg");
        using InMemoryRandomAccessStream output = new();
        var pixels = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            new BitmapTransform(), ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb).AsTask(token);
        BitmapEncoder encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output).AsTask(token);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, decoder.OrientedPixelWidth, decoder.OrientedPixelHeight, 96, 96, pixels.DetachPixelData());
        await encoder.FlushAsync().AsTask(token);
        output.Seek(0); byte[] png = new byte[checked((int)output.Size)]; await output.AsStreamForRead().ReadExactlyAsync(png, token);
        return ImageDrawingFactory.Create(png, decoder.OrientedPixelWidth, decoder.OrientedPixelHeight);
    }

    private static uint Dimension(double value) => double.IsFinite(value) && value is > 0 and <= 32768 ? (uint)Math.Max(1, Math.Ceiling(value)) : throw new InvalidDataException("The SVG dimensions are invalid.");

    private static double SvgLength(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.EndsWith('%')) return 0;
        string value = text.Trim(); double factor = 1;
        foreach (var (unit, scale) in new[] { ("px", 1d), ("pt", 96d / 72), ("pc", 16d), ("in", 96d), ("cm", 96d / 2.54), ("mm", 96d / 25.4) })
            if (value.EndsWith(unit, StringComparison.OrdinalIgnoreCase)) { value = value[..^unit.Length]; factor = scale; break; }
        return double.TryParse(value, CultureInfo.InvariantCulture, out double size) ? size * factor : 0;
    }
}
