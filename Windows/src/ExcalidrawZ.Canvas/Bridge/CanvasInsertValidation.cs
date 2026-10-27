using System.Text.Json;

namespace ExcalidrawZ.Canvas.Bridge;

internal static class CanvasInsertValidation
{
    public static string? ValidateMermaidPreviewRequest(JsonElement payload)
        => Text(payload, "source", 100_000) is null ? "Enter a Mermaid definition of at most 100,000 characters." : null;

    public static string? ValidateMermaidPreviewResponse(JsonElement payload)
        => Text(payload, "blobData", 16_000_000) is null ? "The Mermaid preview image is missing or too large." : null;

    public static string? ValidatePdfDrop(JsonElement payload)
        => Text(payload, "contextId", 2048) is null || Text(payload, "fileName", 1024) is null ||
            Text(payload, "base64", 28_000_000) is null || !FiniteNumber(payload, "sceneX") || !FiniteNumber(payload, "sceneY")
            ? "The dropped PDF data, position or canvas context is invalid." : null;

    public static string? Validate(JsonElement payload)
    {
        if (Text(payload, "contextId", 2048) is null) return "An insertion requires a canvas contextId.";
        return Text(payload, "kind", 32) switch
        {
            "mermaid" or "latex" => Text(payload, "source", 100_000) is null
                ? "Enter an expression of at most 100,000 characters." : null,
            "pdfViewer" => Text(payload, "base64", 28_000_000) is null ||
                !PositiveNumber(payload, "totalPages", 10_000) || !OptionalPosition(payload)
                ? "The PDF data or page count is invalid." : null,
            "pdfTiles" => ValidatePages(payload),
            "libraryItem" => ValidateLibraryItem(payload),
            _ => "The insertion kind is not supported.",
        };
    }


    private static string? ValidateLibraryItem(JsonElement payload)
    {
        if (!payload.TryGetProperty("elements", out var elements) || elements.ValueKind != JsonValueKind.Array ||
            elements.GetArrayLength() is < 1 or > 5000) return "A library item requires drawing elements.";
        HashSet<string> ids = new(StringComparer.Ordinal);
        foreach (var element in elements.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object || Text(element, "id", 256) is not { } id || !ids.Add(id) ||
                Text(element, "type", 64) is null || !FiniteNumber(element, "x") || !FiniteNumber(element, "y") ||
                !FiniteNumber(element, "width") || !FiniteNumber(element, "height")) return "A library element is invalid.";
        }
        if (payload.TryGetProperty("files", out var files) && files.ValueKind != JsonValueKind.Object) return "Library image files must be an object.";
        if (payload.TryGetProperty("position", out var position) && (position.ValueKind != JsonValueKind.Object ||
            !FiniteNumber(position, "x") || !FiniteNumber(position, "y"))) return "The library drop position is invalid.";
        return null;
    }

    private static bool FiniteNumber(JsonElement payload, string key) =>
        payload.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetDouble(out double number) && double.IsFinite(number);

    private static bool OptionalPosition(JsonElement payload) => !payload.TryGetProperty("position", out var position) ||
        (position.ValueKind == JsonValueKind.Object && FiniteNumber(position, "x") && FiniteNumber(position, "y"));

    private static string? ValidatePages(JsonElement payload)
    {
        if (Text(payload, "direction", 16) is not ("vertical" or "horizontal") ||
            !PositiveNumber(payload, "itemsPerLine", 100) ||
            !payload.TryGetProperty("pages", out var pages) || pages.ValueKind != JsonValueKind.Array ||
            pages.GetArrayLength() is < 1 or > 100) return "The PDF layout or page count is invalid.";
        long totalLength = 0;
        foreach (var page in pages.EnumerateArray())
        {
            if (page.ValueKind != JsonValueKind.Object || Text(page, "imageData", 28_000_000) is not { } data ||
                !data.StartsWith("data:image/png;base64,", StringComparison.Ordinal) ||
                !PositiveNumber(page, "width", 10_000) || !PositiveNumber(page, "height", 10_000))
                return "A PDF page image is invalid.";
            totalLength += data.Length;
        }
        return totalLength > 44_000_000 ? "The rendered PDF is too large to insert." : null;
    }

    private static string? Text(JsonElement payload, string key, int maxLength) =>
        payload.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String &&
        value.GetString() is { } text && !string.IsNullOrWhiteSpace(text) && text.Length <= maxLength ? text : null;

    private static bool PositiveNumber(JsonElement payload, string key, double maximum) =>
        payload.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetDouble(out double number) && double.IsFinite(number) && number > 0 && number <= maximum;
}
