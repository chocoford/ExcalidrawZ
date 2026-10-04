using System.Text;
using System.Text.Json;
using ExcalidrawZ.Domain.Documents;

namespace ExcalidrawZ.Storage.Documents;

public sealed class FileHistoryStore(string directory, IAtomicDocumentStore? documentWriter = null, TimeProvider? clock = null) : IDisposable
{
    public const int MaximumCheckpoints = 50;
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly IAtomicDocumentStore writer = documentWriter ?? new AtomicFileDocumentStore();
    private readonly TimeProvider time = clock ?? TimeProvider.System;
    private string IndexPath => Path.Combine(directory, "index.json");
    private string ContentPath(Guid id) => Path.Combine(directory, "snapshots", $"{id:N}.excalidraw");

    public void Dispose() => gate.Dispose();

    public async Task<IReadOnlyList<FileHistoryCheckpoint>> LoadAsync(string path, CancellationToken token = default)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try { return (await ReadIndexAsync(token).ConfigureAwait(false)).GetValueOrDefault(Path.GetFullPath(path), []).OrderByDescending(item => item.UpdatedAt).ToArray(); }
        finally { gate.Release(); }
    }

    public async Task<ExcalidrawDocument> ReadDocumentAsync(string path, FileHistoryCheckpoint checkpoint, CancellationToken token = default)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var index = await ReadIndexAsync(token).ConfigureAwait(false);
            FileHistoryCheckpoint stored = index.GetValueOrDefault(Path.GetFullPath(path), []).FirstOrDefault(item => item.Id == checkpoint.Id && item.ContentId == checkpoint.ContentId)
                ?? throw new InvalidOperationException("This checkpoint has changed or no longer belongs to the active drawing. Reopen its preview.");
            byte[] bytes = await File.ReadAllBytesAsync(ContentPath(checkpoint.ContentId), token).ConfigureAwait(false);
            if (bytes.LongLength != stored.ByteCount || DocumentFileAccess.ComputeVersion(bytes) != stored.ContentHash)
                throw new InvalidDataException("The checkpoint content is incomplete or damaged.");
            return ExcalidrawDocument.Parse(Encoding.UTF8.GetString(bytes));
        }
        finally { gate.Release(); }
    }

    public async Task<FileHistoryCheckpoint> RecordAsync(
        string path, ExcalidrawDocument document, FileCheckpointSource source = FileCheckpointSource.User,
        Guid? checkpointToUpdate = null, string? description = null, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!Enum.IsDefined(source)) throw new ArgumentOutOfRangeException(nameof(source));
        string fullPath = Path.GetFullPath(path);
        byte[] bytes = Encoding.UTF8.GetBytes(document.ToJson());
        int elementCount = document.Root.TryGetProperty("elements", out var elements) ? elements.EnumerateArray().Count(element =>
            !element.TryGetProperty("isDeleted", out var deleted) || deleted.ValueKind != JsonValueKind.True) : 0;
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var index = await ReadIndexAsync(token).ConfigureAwait(false);
            var previous = index.GetValueOrDefault(fullPath, []);
            FileHistoryCheckpoint? existing = source == FileCheckpointSource.User
                ? previous.FirstOrDefault(item => item.Id == checkpointToUpdate && item.Source == FileCheckpointSource.User) : null;
            FileHistoryCheckpoint checkpoint = new(existing?.Id ?? Guid.NewGuid(), Guid.NewGuid(), time.GetUtcNow(),
                Path.GetFileNameWithoutExtension(path), source, description, bytes.LongLength, elementCount, DocumentFileAccess.ComputeVersion(bytes));
            // Publish immutable content first, then its index; an interrupted update keeps the previous complete checkpoint.
            await writer.WriteAsync(ContentPath(checkpoint.ContentId), bytes, token).ConfigureAwait(false);
            index[fullPath] = previous.Where(item => item.Id != checkpoint.Id).Prepend(checkpoint)
                .OrderByDescending(item => item.UpdatedAt).Take(MaximumCheckpoints).ToList();
            await WriteIndexAsync(index, token).ConfigureAwait(false);
            CleanupContent(previous, index[fullPath]);
            return checkpoint;
        }
        finally { gate.Release(); }
    }

    public async Task DeleteAsync(string path, Guid id, CancellationToken token = default)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var index = await ReadIndexAsync(token).ConfigureAwait(false);
            string key = Path.GetFullPath(path);
            var previous = index.GetValueOrDefault(key, []);
            var remaining = previous.Where(item => item.Id != id).ToList();
            if (remaining.Count == previous.Count) return;
            if (remaining.Count == 0) index.Remove(key); else index[key] = remaining;
            await WriteIndexAsync(index, token).ConfigureAwait(false);
            CleanupContent(previous, remaining);
        }
        finally { gate.Release(); }
    }

    public async Task RelocateAsync(string oldPath, string newPath, CancellationToken token = default)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var index = await ReadIndexAsync(token).ConfigureAwait(false);
            string oldRoot = Path.GetFullPath(oldPath), newRoot = Path.GetFullPath(newPath);
            var moved = index.Where(pair => IsAtOrUnder(pair.Key, oldRoot)).ToArray();
            foreach (var pair in moved) index.Remove(pair.Key);
            foreach (var pair in moved)
            {
                string destination = pair.Key.Equals(oldRoot, StringComparison.OrdinalIgnoreCase)
                    ? newRoot : Path.Combine(newRoot, Path.GetRelativePath(oldRoot, pair.Key));
                if (index.ContainsKey(destination)) throw new IOException("The destination already has file history.");
                index[destination] = pair.Value;
            }
            if (moved.Length > 0) await WriteIndexAsync(index, token).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }

    public async Task RemoveUnderAsync(string path, CancellationToken token = default)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var index = await ReadIndexAsync(token).ConfigureAwait(false);
            string root = Path.GetFullPath(path);
            var removed = index.Where(pair => IsAtOrUnder(pair.Key, root)).ToArray();
            if (removed.Length == 0) return;
            foreach (var pair in removed) index.Remove(pair.Key);
            await WriteIndexAsync(index, token).ConfigureAwait(false);
            CleanupContent(removed.SelectMany(pair => pair.Value), []);
        }
        finally { gate.Release(); }
    }

    private async Task<Dictionary<string, List<FileHistoryCheckpoint>>> ReadIndexAsync(CancellationToken token)
    {
        if (!File.Exists(IndexPath)) return new(StringComparer.OrdinalIgnoreCase);
        var stored = JsonSerializer.Deserialize<HistoryIndex>(await File.ReadAllTextAsync(IndexPath, token).ConfigureAwait(false), JsonOptions);
        if (stored is null || stored.Version != 1 || stored.Documents is null) throw new InvalidDataException("The saved history index is invalid.");
        var index = new Dictionary<string, List<FileHistoryCheckpoint>>(stored.Documents, StringComparer.OrdinalIgnoreCase);
        HashSet<Guid> contentIds = [];
        foreach (var pair in index)
        {
            if (!Path.IsPathFullyQualified(pair.Key) || pair.Value is null || pair.Value.Count > MaximumCheckpoints || pair.Value.Any(item => item is null) ||
                pair.Value.Select(item => item.Id).Distinct().Count() != pair.Value.Count || pair.Value.Any(item =>
                    item.Id == Guid.Empty || item.ContentId == Guid.Empty || !contentIds.Add(item.ContentId) ||
                    item.ByteCount < 0 || item.ElementCount < 0 || !Enum.IsDefined(item.Source) ||
                    item.ContentHash is null || item.ContentHash.Length != 64 || !item.ContentHash.All(Uri.IsHexDigit)))
                throw new InvalidDataException("The saved history index is invalid.");
        }
        return index;
    }

    private Task WriteIndexAsync(Dictionary<string, List<FileHistoryCheckpoint>> index, CancellationToken token) =>
        writer.WriteAsync(IndexPath, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new HistoryIndex(1, index), JsonOptions)), token);

    private void CleanupContent(IEnumerable<FileHistoryCheckpoint> previous, IEnumerable<FileHistoryCheckpoint> remaining)
    {
        var retained = remaining.Select(item => item.ContentId).ToHashSet();
        foreach (var checkpoint in previous.Where(item => !retained.Contains(item.ContentId)))
        {
            try { File.Delete(ContentPath(checkpoint.ContentId)); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static bool IsAtOrUnder(string path, string root)
    {
        string relative = Path.GetRelativePath(root, path);
        return relative == "." || !Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal);
    }

    private sealed record HistoryIndex(int Version, Dictionary<string, List<FileHistoryCheckpoint>> Documents);
}
