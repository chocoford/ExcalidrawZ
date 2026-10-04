using System.Text.Json;
using ExcalidrawZ.Domain.Libraries;
using ExcalidrawZ.Storage.Documents;

namespace ExcalidrawZ.Storage.Libraries;

public sealed class CanvasLibraryStore(string path)
{
    private readonly AtomicFileDocumentStore writer = new();

    public IReadOnlyList<CanvasLibrary> Load()
    {
        if (!File.Exists(path)) return [];
        using JsonDocument json = JsonDocument.Parse(File.ReadAllText(path));
        if (json.RootElement.GetProperty("version").GetInt32() != 1)
            throw new JsonException("Unsupported library store version.");
        return json.RootElement.GetProperty("libraries").EnumerateArray().Select(library =>
            new CanvasLibrary(library.GetProperty("id").GetGuid(),
                library.GetProperty("name").GetString() ?? "Untitled",
                ExcalidrawLibraryDocument.Parse(library.GetProperty("document").GetRawText()))).ToArray();
    }

    public Task SaveAsync(IReadOnlyList<CanvasLibrary> libraries)
    {
        string json = JsonSerializer.Serialize(new
        {
            version = 1,
            libraries = libraries.Select(library => new { id = library.Id, name = library.Name, document = library.Document.Root }),
        });
        return writer.WriteTextAsync(path, json);
    }

    public static IReadOnlyList<CanvasLibrary> Merge(
        IReadOnlyList<CanvasLibrary> existing, IEnumerable<CanvasLibrary> imports)
    {
        List<CanvasLibrary> result = [.. existing];
        foreach (CanvasLibrary imported in imports)
        {
            int index = result.FindIndex(library => library.Name.Equals(imported.Name, StringComparison.OrdinalIgnoreCase));
            if (index < 0) { result.Add(imported); continue; }
            CanvasLibrary current = result[index];
            HashSet<string> ids = current.Document.Items.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
            result[index] = current with { Document = current.Document.WithItems(
                current.Document.Items.Select(item => item.Root).Concat(imported.Document.Items.Where(item => ids.Add(item.Id)).Select(item => item.Root)),
                imported.Document.Root.TryGetProperty("files", out var files) ? files : null) };
        }
        return result;
    }
}
