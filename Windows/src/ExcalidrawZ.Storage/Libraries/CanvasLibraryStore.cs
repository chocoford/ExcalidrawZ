using System.Text.Json;
using ExcalidrawZ.Domain.Libraries;
using ExcalidrawZ.Storage.Documents;

namespace ExcalidrawZ.Storage.Libraries;

public sealed record CanvasLibraryImport(CanvasLibrary Source, CanvasLibrary Selection, Guid? ReplacementId = null);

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

    public Task SaveAsync(IReadOnlyList<CanvasLibrary> libraries) => UpdateAsync(_ => libraries);

    public async Task<IReadOnlyList<CanvasLibrary>> UpdateAsync(
        Func<IReadOnlyList<CanvasLibrary>, IReadOnlyList<CanvasLibrary>> update)
    {
        using var lease = await StorageFileLease.AcquireAsync(path + ".lock").ConfigureAwait(false);
        IReadOnlyList<CanvasLibrary> libraries = update(Load());
        await WriteAsync(libraries).ConfigureAwait(false);
        return libraries;
    }

    public async Task<bool> TrySaveAsync(IReadOnlyList<CanvasLibrary> expected, IReadOnlyList<CanvasLibrary> libraries)
    {
        using var lease = await StorageFileLease.AcquireAsync(path + ".lock").ConfigureAwait(false);
        IReadOnlyList<CanvasLibrary> current = Load();
        if (current.Count != expected.Count || !current.Zip(expected).All(pair =>
            pair.First.Id == pair.Second.Id && pair.First.Name == pair.Second.Name &&
            JsonElement.DeepEquals(pair.First.Document.Root, pair.Second.Document.Root)))
            return false;

        await WriteAsync(libraries).ConfigureAwait(false);
        return true;
    }

    private Task WriteAsync(IReadOnlyList<CanvasLibrary> libraries)
    {
        string json = JsonSerializer.Serialize(new
        {
            version = 1,
            libraries = libraries.Select(library => new { id = library.Id, name = library.Name, document = library.Document.Root }),
        });
        return writer.WriteTextAsync(path, json);
    }

    public static (CanvasLibraryImport[] Imports, bool Ambiguous) PlanImport(
        IReadOnlyList<CanvasLibrary> existing, IReadOnlyList<CanvasLibraryImport> imports)
    {
        bool ambiguous = false;
        var candidates = existing.Select(library => (library.Id, library.Name, Items: ItemIds(library))).ToArray();
        var planned = imports.Select(import =>
        {
            var ids = ItemIds(import.Source);
            var matches = candidates.Select(candidate => (candidate.Id, Score: Match(import.Source.Name, ids, candidate.Name, candidate.Items)))
                .Where(candidate => candidate.Score > 0).OrderByDescending(candidate => candidate.Score).Take(2).ToArray();
            bool tied = matches.Length == 2 && matches[0].Score == matches[1].Score;
            ambiguous |= tied;
            return import with { ReplacementId = matches.Length == 0 || tied ? null : matches[0].Id };
        }).ToArray();
        var sharedTargets = planned.Where(import => import.ReplacementId is not null).GroupBy(import => import.ReplacementId)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet();
        return (planned.Select(import => sharedTargets.Contains(import.ReplacementId) ? import with { ReplacementId = null } : import).ToArray(),
            ambiguous || sharedTargets.Count > 0);
    }

    public static IReadOnlyList<CanvasLibrary> ApplyImport(IReadOnlyList<CanvasLibrary> existing, IReadOnlyList<CanvasLibraryImport> imports)
    {
        var updates = imports.Where(import => import.ReplacementId is not null).ToArray();
        if (updates.Length > 0 && !PlanImport(existing, imports).Imports.Select(import => import.ReplacementId)
            .SequenceEqual(imports.Select(import => import.ReplacementId)))
            throw new InvalidOperationException("The library match changed. Try importing again.");

        var replacements = updates.ToDictionary(import => import.ReplacementId!.Value, import => import.Selection.Document);
        return existing.Select(library => replacements.TryGetValue(library.Id, out var document) ? library with { Document = document } : library)
            .Concat(imports.Where(import => import.ReplacementId is null).Select(import => import.Selection with { Id = Guid.NewGuid() })).ToArray();
    }

    private static HashSet<string> ItemIds(CanvasLibrary library) => library.Document.Items.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);

    private static int Match(string name, HashSet<string> ids, string otherName, HashSet<string> otherIds)
    {
        name = name.Trim();
        bool sameName = name.Length > 0 && name.Equals(otherName.Trim(), StringComparison.OrdinalIgnoreCase);
        if (ids.Count > 0 && ids.SetEquals(otherIds))
        {
            if (sameName) return 5;
            if (ids.Count > 1) return 4;
        }
        int shared = ids.Count(otherIds.Contains);
        if (sameName) return shared > 0 ? 3 : 1;
        return shared > 1 && shared > Math.Max(ids.Count, otherIds.Count) / 2 ? 2 : 0;
    }
}
