using System.Text.Json;

namespace ExcalidrawZ.Storage.Documents;

/// <summary>Path-shaped adapters for linked storage; My Files metadata belongs to catalog identities.</summary>
internal static class LibraryMetadataIndex
{
    public static Dictionary<string, T> Merge<T>(LibraryCatalog? catalog, string kind, Dictionary<string, T> legacy,
        Func<string, string?> filePath, Func<string, string> key, JsonSerializerOptions options)
    {
        if (catalog is null) return legacy;
        catalog.ImportMetadata(kind, legacy.Where(pair => filePath(pair.Key) is { } path && catalog.Contains(path))
            .ToDictionary(pair => filePath(pair.Key)!, pair => JsonSerializer.SerializeToUtf8Bytes(pair.Value, options), StringComparer.OrdinalIgnoreCase));
        Dictionary<string, T> result = new(legacy.Where(pair => filePath(pair.Key) is not { } path || !catalog.Contains(path)), legacy.Comparer);
        foreach (var value in catalog.ReadMetadata(kind))
            result[key(value.Path)] = JsonSerializer.Deserialize<T>(value.Content, options) ?? throw new InvalidDataException("Invalid My Files metadata.");
        return result;
    }

    public static Dictionary<string, T> Save<T>(LibraryCatalog? catalog, string kind, Dictionary<string, T> values,
        Func<string, string?> filePath, JsonSerializerOptions options)
    {
        if (catalog is null) return values;
        catalog.ReplaceMetadata(kind, values.Where(pair => filePath(pair.Key) is { } path && catalog.Contains(path))
            .ToDictionary(pair => filePath(pair.Key)!, pair => JsonSerializer.SerializeToUtf8Bytes(pair.Value, options), StringComparer.OrdinalIgnoreCase));
        return new(values.Where(pair => filePath(pair.Key) is not { } path || !catalog.Contains(path)), values.Comparer);
    }
}
