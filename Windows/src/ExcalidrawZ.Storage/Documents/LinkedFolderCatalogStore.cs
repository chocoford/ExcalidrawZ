using System.Text.Json;
using ExcalidrawZ.Domain.Documents;

namespace ExcalidrawZ.Storage.Documents;

public sealed record LinkedFolderReference(string Name, string Path);
public sealed record LinkedFolderIndex(string Path, IReadOnlyList<DrawingBrowserEntry> Entries);

public sealed record LinkedFolderCatalog
{
    public int Version { get; init; } = 1;
    public IReadOnlyList<LinkedFolderReference> Roots { get; init; } = [];
    public IReadOnlyList<LinkedFolderIndex> Folders { get; init; } = [];
}

/// <summary>Persists linked roots and the metadata of folders already indexed, without copying drawings.</summary>
public sealed class LinkedFolderCatalogStore(string path, IAtomicDocumentStore? documentWriter = null) : IDisposable
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    private readonly SemaphoreSlim saveGate = new(1, 1);
    private readonly IAtomicDocumentStore writer = documentWriter ?? new AtomicFileDocumentStore();

    public LinkedFolderCatalog Load() => File.Exists(path)
        ? Normalize(JsonSerializer.Deserialize<LinkedFolderCatalog>(File.ReadAllText(path), Options)
            ?? throw new InvalidDataException("The saved local folder index is empty."))
        : new();

    public async Task SaveAsync(LinkedFolderCatalog catalog, CancellationToken cancellationToken = default)
    {
        // Freeze the complete snapshot before queuing the write; a later unlink must win.
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(Normalize(catalog), Options);
        await saveGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { await writer.WriteAsync(path, bytes, cancellationToken).ConfigureAwait(false); }
        finally { saveGate.Release(); }
    }

    public void Dispose() => saveGate.Dispose();

    private static LinkedFolderCatalog Normalize(LinkedFolderCatalog catalog)
    {
        if (catalog.Version != 1 || catalog.Roots is null || catalog.Folders is null)
            throw new InvalidDataException("The saved local folder index has an unsupported format.");

        LinkedFolderReference[] roots = catalog.Roots.Select(root =>
        {
            if (root is null) throw new InvalidDataException("The saved local folder reference is invalid.");
            string fullPath = NormalizePath(root.Path);
            string name = string.IsNullOrWhiteSpace(root.Name) ? Path.GetFileName(fullPath) : root.Name;
            return new LinkedFolderReference(string.IsNullOrWhiteSpace(name) ? fullPath : name, fullPath);
        }).DistinctBy(root => root.Path, StringComparer.OrdinalIgnoreCase).ToArray();

        Dictionary<string, LinkedFolderIndex> folders = new(StringComparer.OrdinalIgnoreCase);
        foreach (LinkedFolderIndex folder in catalog.Folders)
        {
            if (folder is null || folder.Entries is null)
                throw new InvalidDataException("The saved local folder entries are invalid.");
            string folderPath = NormalizePath(folder.Path);
            if (!roots.Any(root => IsWithin(folderPath, root.Path))) continue;
            List<DrawingBrowserEntry> entries = [];
            foreach (DrawingBrowserEntry entry in folder.Entries)
            {
                if (entry is null) throw new InvalidDataException("The saved drawing reference is invalid.");
                string entryPath = NormalizePath(entry.Path);
                if (!string.Equals(Path.GetDirectoryName(entryPath), folderPath, StringComparison.OrdinalIgnoreCase)) continue;
                string extension = Path.GetExtension(entryPath);
                if (!entry.IsDirectory && !extension.Equals(".excalidraw", StringComparison.OrdinalIgnoreCase) &&
                    !extension.Equals(".json", StringComparison.OrdinalIgnoreCase)) continue;
                entries.Add(entry with
                {
                    Path = entryPath,
                    Name = entry.IsDirectory ? Path.GetFileName(entryPath) : Path.GetFileNameWithoutExtension(entryPath),
                });
            }
            folders[folderPath] = new(folderPath, entries.DistinctBy(entry => entry.Path, StringComparer.OrdinalIgnoreCase).ToArray());
        }
        return new() { Roots = roots, Folders = folders.Values.ToArray() };
    }

    private static string NormalizePath(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || !Path.IsPathFullyQualified(value))
            throw new InvalidDataException("A saved local folder path is invalid.");
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(value));
    }

    private static bool IsWithin(string candidate, string root) =>
        candidate.Equals(root, StringComparison.OrdinalIgnoreCase) ||
        candidate.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
}
