using System.Text.Json;
using System.Text.Json.Nodes;
using System.Security.Cryptography;
using System.Text;

namespace ExcalidrawZ.Domain.Libraries;

public sealed record ExcalidrawLibraryItem(string Id, string Name, JsonElement Root)
{
    public JsonElement Elements => Root.GetProperty("elements");
}

public sealed record CanvasLibrary(Guid Id, string Name, ExcalidrawLibraryDocument Document);

public sealed class ExcalidrawLibraryDocument
{
    private static readonly JsonSerializerOptions ExportOptions = new() { WriteIndented = true };
    public const int MaxFileBytes = 32 * 1024 * 1024;
    public const int MaxItems = 5000;

    private ExcalidrawLibraryDocument(JsonElement root, IReadOnlyList<ExcalidrawLibraryItem> items)
    {
        Root = root;
        Items = items;
    }

    public JsonElement Root { get; }
    public IReadOnlyList<ExcalidrawLibraryItem> Items { get; }

    public static ExcalidrawLibraryDocument Parse(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        if (System.Text.Encoding.UTF8.GetByteCount(json) > MaxFileBytes)
            throw new JsonException("Choose a library smaller than 32 MB.");
        using JsonDocument parsed = JsonDocument.Parse(json);
        var header = parsed.RootElement;
        if (header.ValueKind != JsonValueKind.Object || !header.TryGetProperty("type", out var type) ||
            type.ValueKind != JsonValueKind.String || type.GetString() != "excalidrawlib" ||
            !header.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number ||
            !version.TryGetInt32(out int versionNumber) || versionNumber is not (1 or 2))
            throw new JsonException("This file is not a supported Excalidraw library.");
        JsonObject root = JsonNode.Parse(json)!.AsObject();
        if (root["files"] is not null and not JsonObject) throw new JsonException("Library image files must be an object.");
        if (root["files"] is null) root.Remove("files");

        if (root["version"]!.GetValue<int>() == 1)
        {
            JsonArray legacy = root["library"] as JsonArray ?? throw new JsonException("Missing library items.");
            JsonArray converted = [];
            foreach (JsonNode? elements in legacy)
                converted.Add(new JsonObject
                {
                    ["id"] = StableItemId(elements, converted.Count), ["name"] = "Untitled", ["status"] = "published",
                    ["created"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), ["elements"] = elements?.DeepClone(),
                });
            root.Remove("library");
            root["libraryItems"] = converted;
            root["version"] = 2;
        }
        JsonArray itemNodes = root["libraryItems"] as JsonArray ?? throw new JsonException("Missing library items.");
        if (itemNodes.Count > MaxItems) throw new JsonException("A library supports at most 5,000 items.");
        List<ExcalidrawLibraryItem> items = [];
        HashSet<string> ids = new(StringComparer.Ordinal);
        foreach (JsonNode? node in itemNodes)
        {
            if (node is not JsonObject item || item["elements"] is not JsonArray elements || elements.Count is < 1 or > 5000 ||
                elements.Any(element => element is not JsonObject))
                throw new JsonException("Every library item must contain drawing elements.");
            var elementIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonNode? element in elements)
            {
                JsonElement value = JsonSerializer.SerializeToElement(element);
                if (!value.TryGetProperty("id", out var elementId) || elementId.ValueKind != JsonValueKind.String ||
                    string.IsNullOrWhiteSpace(elementId.GetString()) || !elementIds.Add(elementId.GetString()!) ||
                    !value.TryGetProperty("type", out var elementType) || elementType.ValueKind != JsonValueKind.String ||
                    string.IsNullOrWhiteSpace(elementType.GetString()) || !HasFiniteGeometry(value))
                    throw new JsonException("A library element has an invalid ID, type or geometry.");
            }
            string id = ReadString(item, "id") ?? StableItemId(elements, items.Count);
            if (string.IsNullOrWhiteSpace(id) || !ids.Add(id)) throw new JsonException("Library item IDs must be unique.");
            item["id"] = id;
            item["status"] ??= "published";
            item["created"] ??= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            string name = ReadString(item, "name")?.Trim() ?? "Untitled";
            items.Add(new(id, string.IsNullOrEmpty(name) ? "Untitled" : name, JsonSerializer.SerializeToElement(item)));
        }
        root["source"] ??= "https://excalidraw.com";
        return new(JsonSerializer.SerializeToElement(root), items);
    }

    public ExcalidrawLibraryDocument WithItems(IEnumerable<JsonElement> items, JsonElement? additionalFiles = null)
    {
        JsonObject root = JsonNode.Parse(Root.GetRawText())!.AsObject();
        root["libraryItems"] = new JsonArray(items.Select(item => JsonNode.Parse(item.GetRawText())).ToArray());
        if (additionalFiles is { } files)
        {
            JsonObject combined = root["files"] as JsonObject ?? new JsonObject();
            foreach (var file in files.EnumerateObject())
            {
                JsonNode? data = JsonNode.Parse(file.Value.GetRawText());
                if (combined.TryGetPropertyValue(file.Name, out var existing) && !JsonNode.DeepEquals(existing, data))
                    throw new JsonException("Two library images have conflicting file IDs.");
                combined[file.Name] = data;
            }
            root["files"] = combined;
        }
        return Parse(root.ToJsonString());
    }

    private static string? ReadString(JsonObject node, string key)
    {
        if (node[key] is null) return null;
        if (node[key] is JsonValue value && value.TryGetValue<string>(out var text)) return text;
        throw new JsonException($"Library {key} must be a string.");
    }

    private static string StableItemId(JsonNode? elements, int index) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{index}:{elements?.ToJsonString()}")));

    private static bool HasFiniteGeometry(JsonElement element)
    {
        foreach (string key in new[] { "x", "y", "width", "height" })
            if (!element.TryGetProperty(key, out var value) || value.ValueKind != JsonValueKind.Number ||
                !value.TryGetDouble(out double number) || !double.IsFinite(number)) return false;
        return true;
    }

    public string ToJson() => JsonSerializer.Serialize(Root, ExportOptions);
}
