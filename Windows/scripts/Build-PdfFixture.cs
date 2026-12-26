#:project ../src/ExcalidrawZ.Domain/ExcalidrawZ.Domain.csproj

using System.Text.Json;
using ExcalidrawZ.Domain.Documents;

if (args.Length is < 2 or > 3) throw new ArgumentException("Specify an input SVG, output HTML path, and optional PDF options JSON.");
DrawingPdfOptions options = DrawingPdfOptions.OriginalDrawing;
if (args.Length == 3)
{
    using JsonDocument settings = JsonDocument.Parse(args[2]);
    JsonElement root = settings.RootElement;
    options = new(
        Paper: root.TryGetProperty("Paper", out var paper) ? Enum.Parse<DrawingPdfPaper>(paper.GetString()!) : DrawingPdfPaper.A4,
        Orientation: root.TryGetProperty("Orientation", out var orientation) ? Enum.Parse<DrawingPdfOrientation>(orientation.GetString()!) : DrawingPdfOrientation.Portrait,
        Pagination: root.TryGetProperty("Pagination", out var pagination) ? Enum.Parse<DrawingPdfPagination>(pagination.GetString()!) : DrawingPdfPagination.Fit,
        MarginInches: root.TryGetProperty("MarginInches", out var margin) ? margin.GetDouble() : 0.5,
        ScalePercent: root.TryGetProperty("ScalePercent", out var scale) ? scale.GetDouble() : 100);
}
DrawingPdfDocument document = DrawingPdfDocument.FromSvg(await File.ReadAllTextAsync(args[0]), options);
await File.WriteAllTextAsync(args[1], document.Html);
using Utf8JsonWriter output = new(Console.OpenStandardOutput());
output.WriteStartObject();
output.WriteNumber(nameof(document.WidthInches), document.WidthInches);
output.WriteNumber(nameof(document.HeightInches), document.HeightInches);
output.WriteNumber(nameof(document.PageCount), document.PageCount);
output.WriteEndObject();
output.Flush();
