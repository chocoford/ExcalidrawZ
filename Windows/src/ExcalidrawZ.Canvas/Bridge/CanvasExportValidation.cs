using System.Text.Json;

namespace ExcalidrawZ.Canvas.Bridge;

public static class CanvasExportValidation
{
    private static readonly string[] BooleanProperties = ["withBackground", "embedScene"];
    public static string? ValidateRequest(JsonElement payload)
    {
        if (!HasString(payload, "contextId")) return "An export requires a canvas context.";
        string? format = ReadString(payload, "format");
        if (format == "snapshot") return null;
        if (format is not ("png" or "svg")) return "Choose a supported export format.";
        if (!payload.TryGetProperty("document", out var document) || document.ValueKind != JsonValueKind.Object ||
            !document.TryGetProperty("elements", out var elements) || elements.ValueKind != JsonValueKind.Array)
            return "An image export requires a drawing snapshot.";
        if (ReadString(payload, "theme") is not ("light" or "dark")) return "Choose a valid export appearance.";
        foreach (string property in BooleanProperties)
            if (!payload.TryGetProperty(property, out var value) || value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                return $"The export property '{property}' must be a boolean.";
        if (!payload.TryGetProperty("scale", out var scale) || scale.ValueKind != JsonValueKind.Number ||
            !scale.TryGetInt32(out int number) || number is < 1 or > 3)
            return "Choose an export scale between 1 and 3.";
        return null;
    }

    public static string? ValidateResponse(JsonElement payload)
    {
        if (!HasString(payload, "contextId")) return "An export response requires a canvas context.";
        return ReadString(payload, "format") switch
        {
            "snapshot" => payload.TryGetProperty("document", out var document) && document.ValueKind == JsonValueKind.Object
                ? null : "The exported drawing snapshot is missing.",
            "png" => HasString(payload, "blobData") ? null : "The exported PNG is missing.",
            "svg" => HasString(payload, "svg") ? null : "The exported SVG is missing.",
            _ => "The export response format is invalid.",
        };
    }

    private static string? ReadString(JsonElement payload, string name) => payload.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    private static bool HasString(JsonElement payload, string name) => !string.IsNullOrWhiteSpace(ReadString(payload, name));
}
