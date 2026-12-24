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
        if (format is "png-status" or "png-chunk" or "png-release")
        {
            if (!HasExportId(payload)) return "The PNG export requires an identifier.";
            if (format == "png-chunk" && (!TryReadInt(payload, "offset", out long offset) || offset < 0 ||
                !TryReadInt(payload, "length", out long length) || length is <= 0 or > 256 * 1024))
                return "The PNG export chunk range is invalid.";
            return null;
        }
        if (format is not ("png" or "svg" or "png-measure" or "png-begin")) return "Choose a supported export format.";
        if (format == "png-begin" && !HasExportId(payload)) return "The PNG export requires an identifier.";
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
            "png-measure" => payload.TryGetProperty("supported", out var supported) && supported.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? null : "The PNG export measurement is invalid.",
            "png-begin" or "png-release" => HasExportId(payload) ? null : "The PNG export has no identifier.",
            "png-status" => HasExportId(payload) && ReadString(payload, "status") is "encoding" or "finished" or "failed" or "cancelled"
                ? null : "The PNG export status is invalid.",
            "png-chunk" => HasExportId(payload) && HasString(payload, "base64") ? null : "The PNG export chunk is incomplete.",
            _ => "The export response format is invalid.",
        };
    }

    private static bool HasExportId(JsonElement payload) => Guid.TryParse(ReadString(payload, "exportID"), out _);
    private static bool TryReadInt(JsonElement payload, string name, out long number)
    {
        number = 0;
        return payload.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out number);
    }

    private static string? ReadString(JsonElement payload, string name) => payload.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    private static bool HasString(JsonElement payload, string name) => !string.IsNullOrWhiteSpace(ReadString(payload, name));
}
