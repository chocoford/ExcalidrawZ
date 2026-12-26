using System.Text.Json;
using System.Text.Json.Nodes;

namespace ExcalidrawZ.Canvas.Input;

/// <summary>The annotation HUD's selection, independent of the defaults for newly drawn elements.</summary>
public sealed record AnnotationSelection(
    string ContextId, string SelectionKey, string[] ElementIds, string[] BoundTextIds,
    string Kind, JsonObject Settings, AnnotationSelectionBounds? Bounds, bool IsInteracting)
{
    public bool CanPresent => ElementIds.Length > 0 && Bounds is not null && !IsInteracting;

    public static AnnotationSelection? Parse(JsonElement payload)
    {
        try
        {
            string context = payload.GetProperty("contextId").GetString()!;
            string selectionKey = payload.GetProperty("selectionKey").GetString()!, kind = payload.GetProperty("kind").GetString()!;
            if (string.IsNullOrWhiteSpace(context) || string.IsNullOrWhiteSpace(selectionKey) || string.IsNullOrWhiteSpace(kind)) return null;
            JsonElement settings = payload.GetProperty("settings");
            if (settings.ValueKind != JsonValueKind.Object) return null;
            string[] ids = ReadIds("elementIds"), bound = ReadIds("boundTextIds");
            AnnotationSelectionBounds? bounds = null;
            if (payload.TryGetProperty("bounds", out var rectangle) && rectangle.ValueKind == JsonValueKind.Object)
            {
                double x = rectangle.GetProperty("x").GetDouble(), y = rectangle.GetProperty("y").GetDouble();
                double w = rectangle.GetProperty("width").GetDouble(), h = rectangle.GetProperty("height").GetDouble();
                if (double.IsFinite(x) && double.IsFinite(y) && double.IsFinite(w) && double.IsFinite(h) && w >= 0 && h >= 0)
                    bounds = new(x, y, w, h);
            }
            return new(context, selectionKey, ids, bound,
                kind, JsonNode.Parse(settings.GetRawText())!.AsObject(),
                bounds, payload.GetProperty("isInteracting").GetBoolean());

            string[] ReadIds(string name)
            {
                JsonElement array = payload.GetProperty(name);
                if (array.GetArrayLength() > 10000) throw new JsonException();
                return array.EnumerateArray().Select(value => value.GetString() ?? throw new JsonException()).ToArray();
            }
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        { return null; }
    }

    // Same control order and element contexts as macOS ElementPropertiesPanel.
    public static IReadOnlyList<string> Controls(string kind)
    {
        string[] text = ["fontFamily", "fontSize", "textAlign"];
        string[] controls = kind switch
        {
            "shape" or "shapeWithText" => ["strokeColor", "backgroundColor", "fillStyle", "strokeWidthKey", "strokeStyle", "roughness", "roundness"],
            "text" => ["strokeColor"],
            "freedraw" => ["strokeColor", "strokeWidthKey", "strokeVariability"],
            "arrow" or "arrowWithText" => ["strokeColor", "strokeWidthKey", "strokeStyle", "roughness", "arrowType", "startArrowhead", "endArrowhead"],
            "mixed" or "mixedWithText" => ["strokeColor", "strokeWidthKey", "strokeStyle"],
            _ => [],
        };
        return [.. controls, .. (kind is "text" or "shapeWithText" or "arrowWithText" or "mixedWithText" ? text : []), "opacity"];
    }
}

public sealed record AnnotationSelectionBounds(double X, double Y, double Width, double Height)
{
    public (double X, double Y) PanelOrigin(double panelWidth, double panelHeight, double viewportWidth, double viewportHeight)
    {
        const double edge = 12, spacing = 40;
        double x = Math.Clamp(X + Width / 2 - panelWidth / 2, edge, Math.Max(edge, viewportWidth - panelWidth - edge));
        double top = Y - spacing - panelHeight;
        double y = top >= edge ? top : Y + Height + spacing;
        return (x, Math.Clamp(y, edge, Math.Max(edge, viewportHeight - panelHeight - edge)));
    }
}
