using System.Text.Json;

namespace ExcalidrawZ.Canvas.Bridge;

internal static class CanvasInsertValidation
{
    public static string? ValidateMathPreviewRequest(JsonElement payload)
    {
        if (payload.TryGetProperty("previewBackground", out var background) &&
            (background.ValueKind != JsonValueKind.String || !Color(background.GetString()))) return "Invalid preview background.";
        if (payload.TryGetProperty("dark", out var dark) && dark.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return "Invalid preview theme.";
        if (Text(payload, "workspace", 16) == "formula")
            return Text(payload, "source", 100_000) is null || !Color(Text(payload, "color", 7)) ? "Enter a LaTeX expression and choose a color." : null;
        if (Text(payload, "workspace", 16) != "function" || !payload.TryGetProperty("expressions", out var expressions) ||
            expressions.ValueKind != JsonValueKind.Array || expressions.GetArrayLength() is < 1 or > 32) return "Enter at least one function.";
        int length = 0;
        bool hasExpression = false;
        foreach (var item in expressions.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("expression", out var expression) ||
                expression.ValueKind != JsonValueKind.String || expression.GetString()!.Length > 10_000 || !Color(Text(item, "colorHex", 7))) return "Invalid function or color.";
            length += expression.GetString()!.Length + 1;
            hasExpression |= !string.IsNullOrWhiteSpace(expression.GetString());
        }
        if (!hasExpression || length > 100_001) return "Enter functions of at most 100,000 characters.";
        foreach (string key in new[] { "xMin", "xMax", "yMin", "yMax" })
            if (!FiniteNumber(payload, key) || Math.Abs(payload.GetProperty(key).GetDouble()) > 1_000_000) return "Invalid axis bounds.";
        if (payload.GetProperty("xMin").GetDouble() >= payload.GetProperty("xMax").GetDouble() ||
            payload.GetProperty("yMin").GetDouble() >= payload.GetProperty("yMax").GetDouble()) return "Each axis minimum must be less than its maximum.";
        foreach (string key in new[] { "xLabel", "yLabel" })
            if (!payload.TryGetProperty(key, out var label) || label.ValueKind != JsonValueKind.String || label.GetString()!.Length > 100) return "Invalid axis label.";
        return !payload.TryGetProperty("showGrid", out var grid) || grid.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
            (payload.TryGetProperty("backgroundColor", out var bg) && bg.ValueKind != JsonValueKind.Null &&
                (bg.ValueKind != JsonValueKind.String || !Color(bg.GetString()))) ? "Invalid plot settings." : null;
    }

    public static string? ValidateMathPreviewResponse(JsonElement payload) => Text(payload, "blobData", 16_000_000) is null
        ? "The math preview image is missing or too large." : ValidateMathImage(payload);

    private static bool Color(string? value)
    {
        if (value is not { Length: 7 } || value[0] != '#') return false;
        for (int index = 1; index < value.Length; index++) if (!Uri.IsHexDigit(value[index])) return false;
        return true;
    }

    private static string? ValidateMathImage(JsonElement payload) => !payload.TryGetProperty("math", out var math) || math.ValueKind != JsonValueKind.Object ||
        Text(math, "svg", 2_000_000) is not { } svg || !svg.TrimStart().StartsWith("<svg", StringComparison.Ordinal) ||
        Text(math, "latex", 100_000) is null || Text(math, "renderer", 32) is not ("mathjax" or "function-plot") ||
        !PositiveNumber(math, "width", 100_000) || !PositiveNumber(math, "height", 100_000) ? "The math SVG or metadata is invalid." : null;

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
            "math" => ValidateMathImage(payload),
            "images" => ValidateImages(payload),
            "pdfViewer" => Text(payload, "base64", 28_000_000) is null ||
                !PositiveNumber(payload, "totalPages", 10_000) || !OptionalPosition(payload)
                ? "The PDF data or page count is invalid." : null,
            "pdfTiles" => ValidatePages(payload),
            "libraryItem" => ValidateLibraryItem(payload),
            _ => "The insertion kind is not supported.",
        };
    }

    private static string? ValidateImages(JsonElement payload)
    {
        if (!payload.TryGetProperty("images", out var images) || images.ValueKind != JsonValueKind.Array || images.GetArrayLength() is < 1 or > 20)
            return "Choose between 1 and 20 images.";
        long length = 0;
        foreach (var image in images.EnumerateArray())
        {
            if (image.ValueKind != JsonValueKind.Object || Text(image, "fileName", 1024) is null ||
                Text(image, "mimeType", 32) is not ("image/png" or "image/jpeg" or "image/jfif" or "image/svg+xml" or "image/gif" or "image/webp" or "image/bmp" or "image/x-icon" or "image/avif") ||
                Text(image, "base64", 27_962_028) is not { } data) return "An image file is invalid or exceeds 20 MB.";
            length += data.Length;
        }
        return length > 44_739_324 ? "The selected images exceed 32 MB." : null;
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
