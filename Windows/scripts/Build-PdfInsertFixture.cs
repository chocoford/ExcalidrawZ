#:property TargetFramework=net10.0-windows10.0.26100.0
#:property SupportedOSPlatformVersion=10.0.22000.0
#:property RuntimeIdentifier=win-x64
#:property Platform=x64

using System.Text.Json;
using Windows.Data.Pdf;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;

if (args.Length != 2) throw new ArgumentException("Specify input PDF and output insertion JSON paths.");
StorageFile file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(args[0]));
using var input = await file.OpenReadAsync();
PdfDocument pdf = await PdfDocument.LoadFromStreamAsync(input);
if (pdf.PageCount != 3) throw new InvalidDataException("The insertion fixture must contain three differently sized pages.");
using MemoryStream json = new();
using (Utf8JsonWriter writer = new(json))
{
    writer.WriteStartObject();
    writer.WriteNumber("totalPages", pdf.PageCount);
    writer.WriteString("base64", Convert.ToBase64String(await File.ReadAllBytesAsync(file.Path)));
    writer.WriteStartArray("pages");
    for (uint index = 0; index < pdf.PageCount; index++)
    {
        using PdfPage page = pdf.GetPage(index);
        const double tileWidth = 400;
        const uint rasterWidth = 800;
        uint rasterHeight = (uint)Math.Ceiling(rasterWidth * page.Size.Height / page.Size.Width);
        using InMemoryRandomAccessStream rendered = new();
        await page.RenderToStreamAsync(rendered, new PdfPageRenderOptions { DestinationWidth = rasterWidth, DestinationHeight = rasterHeight,
            BitmapEncoderId = BitmapEncoder.PngEncoderId, BackgroundColor = Windows.UI.Color.FromArgb(255, 255, 255, 255) });
        rendered.Seek(0);
        using Stream stream = rendered.AsStreamForRead();
        using MemoryStream bytes = new();
        await stream.CopyToAsync(bytes);
        writer.WriteStartObject();
        writer.WriteString("imageData", "data:image/png;base64," + Convert.ToBase64String(bytes.ToArray()));
        writer.WriteNumber("width", tileWidth);
        writer.WriteNumber("height", tileWidth * page.Size.Height / page.Size.Width);
        writer.WriteEndObject();
    }
    writer.WriteEndArray();
    writer.WriteEndObject();
}
await File.WriteAllBytesAsync(args[1], json.ToArray());
Console.WriteLine("Rendered three PDF pages with the native Windows PDF API.");
