using System.Text.Json.Nodes;

namespace ExcalidrawZ.Storage.AI;

/// <summary>Filtered, paged read_file output matching the Apple ReadFileTool.</summary>
public static class AiFileReader
{
    private static readonly string[] SearchKeys = ["id", "type", "frameId", "link"];
    private static readonly string[] TextKeys = ["text", "originalText", "containerId"];
    private static readonly string[] ImageKeys = ["fileId", "status"];
    public static JsonObject Read(JsonObject scene, JsonObject arguments)
    {
        var selected = scene["appState"]?["selectedElementIds"]?.AsObject().Where(pair => pair.Value?.GetValue<bool>() == true).Select(pair => pair.Key).ToHashSet(StringComparer.Ordinal) ?? [];
        HashSet<string> ids = Strings(arguments["ids"]), types = Strings(arguments["types"], StringComparer.OrdinalIgnoreCase);
        string? query = arguments["query"]?.GetValue<string>().Trim();
        var all = (scene["elements"]?.AsArray() ?? []).OfType<JsonObject>().Where(element => arguments["include_deleted"]?.GetValue<bool>() == true || element["isDeleted"]?.GetValue<bool>() != true).ToArray();
        var matching = all.Where(element =>
            (ids.Count == 0 || ids.Contains(String(element, "id"))) && (types.Count == 0 || types.Contains(String(element, "type"))) &&
            (arguments["selected_only"]?.GetValue<bool>() != true || selected.Contains(String(element, "id"))) &&
            (arguments["frame_id"] is null || String(element, "frameId") == arguments["frame_id"]!.GetValue<string>()) &&
            (arguments["group_id"] is null || Strings(element["groupIds"]).Contains(arguments["group_id"]!.GetValue<string>())) &&
            (string.IsNullOrEmpty(query) || SearchValues(element).Any(value => value.Contains(query, StringComparison.OrdinalIgnoreCase)))).ToArray();
        int offset = Math.Max(0, Integer(arguments, "offset", 0)), limit = Math.Clamp(Integer(arguments, "limit", 60), 0, 120), maxPoints = Integer(arguments, "max_points", 20);
        var visible = matching.Skip(offset).Take(limit).Select(element => Simplify(element, maxPoints)).ToArray();
        JsonObject result = new() { ["selectedElementIDs"] = new JsonArray(selected.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray()),
            ["totalElements"] = all.Length, ["matchingElements"] = matching.Length, ["offset"] = offset, ["includedElements"] = visible.Length,
            ["elements"] = new JsonArray(visible.Select(value => (JsonNode?)value).ToArray()) };
        Copy(scene, result, "source", "type", "version");
        if ((long)offset + visible.Length < matching.Length) result["truncatedElements"] = matching.Length - offset - visible.Length;
        if (arguments["include_files"]?.GetValue<bool>() == true && scene["files"] is JsonObject files)
        {
            JsonArray metadata = [];
            foreach (var (id, node) in files)
            {
                if (node is not JsonObject file) continue;
                JsonObject entry = new() { ["id"] = file["id"]?.DeepClone() ?? JsonValue.Create(id) }; Copy(file, entry, "mimeType");
                // Swift's default Codable Date output is seconds from 2001-01-01.
                if (file["created"] is { } created) entry["createdAt"] = created.GetValue<double>() / 1000 - 978307200;
                if (file["lastRetrieved"] is { } retrieved)
                {
                    double seconds = retrieved.GetValue<double>() / 1000;
                    if (seconds > DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000d) seconds /= 1000;
                    entry["lastRetrievedAt"] = seconds - 978307200;
                }
                metadata.Add(entry);
            }
            result["files"] = metadata;
        }
        return result;
    }
    private static JsonObject Simplify(JsonObject element, int maxPoints)
    {
        string type = String(element, "type"); JsonObject bounds = new();
        foreach (string key in new[] { "x", "y", "width", "height" }) bounds[key] = element[key]?.DeepClone() ?? JsonValue.Create(0);
        JsonObject result = new() { ["id"] = element["id"]?.DeepClone(), ["type"] = type, ["bounds"] = bounds, ["isDeleted"] = element["isDeleted"]?.DeepClone() ?? JsonValue.Create(false) };
        Copy(element, result, "frameId", "link"); if (element["groupIds"] is JsonArray { Count: > 0 } groups) result["groupIds"] = groups.DeepClone();
        if (type == "text") Copy(element, result, TextKeys);
        if (type is "line" or "arrow" or "freedraw")
        {
            var points = element["points"]?.AsArray() ?? []; int count = points.Count;
            var visible = maxPoints <= 0 ? points : points.Take(maxPoints);
            if (count > 0) result["points"] = new JsonArray(visible.Select(point => (JsonNode?)Point(point!)).ToArray());
            result["pointCount"] = count;
            if (maxPoints > 0 && count > maxPoints) result["pointsTruncated"] = true;
        }
        if (type is "line" or "arrow")
        {
            Copy(element, result, "startArrowhead", "endArrowhead");
            foreach (string key in new[] { "startBinding", "endBinding" })
                if (element[key] is JsonObject binding)
                {
                    bool fixedBinding = binding["fixedPoint"] is JsonArray && binding["elementId"] is not null && String(binding, "mode") is "inside" or "orbit" or "skip";
                    JsonObject value = new() { ["kind"] = fixedBinding ? "fixed" : "legacy" };
                    Copy(binding, value, "elementId");
                    if (fixedBinding) Copy(binding, value, "fixedPoint", "mode"); else Copy(binding, value, "focus", "gap");
                    result[key] = value;
                }
        }
        if (type == "arrow")
        {
            Copy(element, result, "elbowed", "startIsSpecial", "endIsSpecial");
            if (element["fixedSegments"] is JsonArray segments) result["fixedSegments"] = new JsonArray(segments.Select((segment, index) => (JsonNode?)new JsonObject { ["index"] = index, ["start"] = Point(segment!["start"]!), ["end"] = Point(segment["end"]!) }).ToArray());
        }
        if (type is "image" or "pdf") Copy(element, result, ImageKeys);
        if (type == "image" && element["crop"] is JsonObject crop)
        { JsonObject value = new(); Copy(crop, value, "x", "y", "width", "height", "naturalWidth", "naturalHeight"); result["crop"] = value; }
        if (type == "pdf") Copy(element, result, "currentPage", "totalPages");
        if (type is "frame" or "magicframe") Copy(element, result, "name");
        return result;
    }
    private static JsonObject Point(JsonNode node) => node is JsonArray point
        ? new() { ["x"] = point[0]!.DeepClone(), ["y"] = point[1]!.DeepClone() }
        : new() { ["x"] = node["x"]!.DeepClone(), ["y"] = node["y"]!.DeepClone() };
    private static void Copy(JsonObject source, JsonObject destination, params string[] keys) { foreach (string key in keys) if (source[key] is { } value) destination[key] = value.DeepClone(); }
    private static string String(JsonObject value, string key) => value[key]?.GetValue<string>() ?? "";
    private static HashSet<string> Strings(JsonNode? value, StringComparer? comparer = null) => value?.AsArray().Select(item => item!.GetValue<string>()).ToHashSet(comparer ?? StringComparer.Ordinal) ?? new(comparer ?? StringComparer.Ordinal);
    private static IEnumerable<string> SearchValues(JsonObject element)
    {
        foreach (string key in SearchKeys) yield return String(element, key);
        string type = String(element, "type");
        foreach (string key in type == "text" ? TextKeys : type is "image" or "pdf" ? ImageKeys : type is "frame" or "magicframe" ? ["name"] : Array.Empty<string>()) yield return String(element, key);
    }
    private static int Integer(JsonObject arguments, string key, int fallback)
    {
        if (arguments[key] is not { } value) return fallback;
        double number = System.Text.Json.JsonSerializer.SerializeToElement(value).GetDouble();
        if (!double.IsFinite(number) || number != Math.Truncate(number) || number < int.MinValue || number > int.MaxValue) throw new ArgumentException($"{key} must be an integer.", nameof(arguments));
        return (int)number;
    }
}
