using System.Text.Json.Nodes;

namespace ExcalidrawZ.Domain.Documents;

/// <summary>Composes a screen-sized export without changing the interactive annotation scene.</summary>
public static class ScreenAnnotationDocumentFactory
{
    public static JsonObject Create(JsonObject snapshot, byte[] backgroundPng, uint pixelWidth, uint pixelHeight,
        double viewportWidth, double viewportHeight, ScreenAnnotationViewportArea? exportArea = null)
    {
        if (!double.IsFinite(viewportWidth) || !double.IsFinite(viewportHeight) || viewportWidth <= 0 || viewportHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(viewportWidth));
        ScreenAnnotationViewportArea area = exportArea ?? new(0, 0, viewportWidth, viewportHeight);
        if (!area.IsInside(viewportWidth, viewportHeight)) throw new ArgumentOutOfRangeException(nameof(exportArea));
        JsonObject document = snapshot.DeepClone().AsObject();
        JsonObject state = document["appState"]?.AsObject() ?? new();
        document["appState"] = state;
        double zoom = state["zoom"]?["value"]?.GetValue<double>() ?? 1;
        double scrollX = state["scrollX"]?.GetValue<double>() ?? 0, scrollY = state["scrollY"]?.GetValue<double>() ?? 0;
        if (!double.IsFinite(zoom) || zoom <= 0 || !double.IsFinite(scrollX) || !double.IsFinite(scrollY))
            throw new ArgumentException("The annotation camera is invalid.", nameof(snapshot));
        JsonObject background = JsonNode.Parse(ImageDrawingFactory.Create(backgroundPng, pixelWidth, pixelHeight).ToJson())!.AsObject();
        JsonObject image = background["elements"]![0]!.DeepClone().AsObject();
        image["locked"] = true;
        scrollX -= area.X / zoom; scrollY -= area.Y / zoom;
        image["x"] = -scrollX; image["y"] = -scrollY;
        image["width"] = area.Width / zoom; image["height"] = area.Height / zoom;
        JsonArray elements = document["elements"]!.AsArray();
        elements.Insert(0, image);
        // Loading the editable export regenerates consistent indices in this array order.
        foreach (JsonObject element in elements.OfType<JsonObject>()) element.Remove("index");
        JsonObject files = document["files"]?.AsObject() ?? new();
        document["files"] = files;
        foreach (var entry in background["files"]!.AsObject()) files[entry.Key] = entry.Value!.DeepClone();
        state["width"] = pixelWidth; state["height"] = pixelHeight;
        state["scrollX"] = scrollX; state["scrollY"] = scrollY;
        state["zoom"] = new JsonObject { ["value"] = zoom * pixelWidth / area.Width };
        state["viewBackgroundColor"] = "transparent";
        return document;
    }
}
