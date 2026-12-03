using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using ExcalidrawZ.Domain.Documents;

namespace ExcalidrawZ.Storage.Documents;

public sealed record EmbeddedMediaReference(string DrawingPath, string FileId, bool IsUsed);
public sealed record EmbeddedMediaItem(string Id, string MimeType, byte[] Data, IReadOnlyList<EmbeddedMediaReference> References);
public sealed record EmbeddedMediaScan(IReadOnlyList<EmbeddedMediaItem> Items, IReadOnlyList<string> UnreadableFiles);

public sealed class EmbeddedMediaCatalog(string root, IAtomicDocumentStore writer)
{
    public async Task<EmbeddedMediaScan> ScanAsync(CancellationToken token = default)
    {
        Dictionary<string, (string Mime, byte[] Data, List<EmbeddedMediaReference> References)> media = [];
        List<string> unreadable = [];
        if (!Directory.Exists(root)) return new([], []);
        foreach (string path in Directory.EnumerateFiles(root, "*.excalidraw", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (new FileInfo(path).Length > DrawingSceneImporter.MaximumBytes) { unreadable.Add(path); continue; }
                var document = JsonNode.Parse(await File.ReadAllTextAsync(path, token));
                if (document?["files"] is not JsonObject files) { unreadable.Add(path); continue; }
                HashSet<string> used = (document["elements"]?.AsArray() ?? []).Where(element =>
                    element?["isDeleted"]?.GetValue<bool>() != true && element?["type"]?.GetValue<string>() == "image")
                    .Select(element => element?["fileId"]?.GetValue<string>()).OfType<string>().ToHashSet(StringComparer.Ordinal);
                foreach ((string id, var file) in files)
                {
                    string? url = file?["dataURL"]?.GetValue<string>();
                    if (url is null || !url.StartsWith("data:", StringComparison.Ordinal)) continue;
                    int start = url.IndexOf(";base64,", StringComparison.Ordinal);
                    if (start < 0) continue;
                    byte[] bytes = Convert.FromBase64String(url[(start + 8)..]);
                    string hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
                    if (!media.TryGetValue(hash, out var entry)) entry = (url[5..start], bytes, []);
                    entry.References.Add(new(path, id, used.Contains(id))); media[hash] = entry;
                }
            }
            catch (Exception exception) when (exception is IOException or System.Text.Json.JsonException or FormatException or InvalidOperationException)
            { unreadable.Add(path); }
        }
        return new(media.Select(pair => new EmbeddedMediaItem(pair.Key, pair.Value.Mime, pair.Value.Data, pair.Value.References)).ToArray(), unreadable);
    }

    // Callers flush active editors before cleanup. Re-read each drawing and test live
    // references again; the inventory is only a preview and never authorizes deletion.
    public async Task<int> CleanUnusedAsync(CancellationToken token = default)
    {
        var protection = LibraryBackupStore.ProtectionGate(root); await protection.WaitAsync(token);
        try
        {
        int removed = 0;
        if (!Directory.Exists(root)) return 0;
        foreach (string path in Directory.EnumerateFiles(root, "*.excalidraw", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
        {
            token.ThrowIfCancellationRequested();
            if (new FileInfo(path).Length > DrawingSceneImporter.MaximumBytes) continue;
            byte[] before = await File.ReadAllBytesAsync(path, token);
            JsonObject? document;
            try { document = JsonNode.Parse(before)?.AsObject(); }
            catch (System.Text.Json.JsonException) { continue; }
            if (document?["files"] is not JsonObject files || document["elements"] is not JsonArray elements) continue;
            // Keep media referenced by deleted elements too so scene undo remains valid.
            HashSet<string> referenced = elements.Select(element => element?["fileId"]?.GetValue<string>()).OfType<string>().ToHashSet(StringComparer.Ordinal);
            string[] unused = files.Select(pair => pair.Key).Where(id => !referenced.Contains(id)).ToArray();
            if (unused.Length == 0) continue;
            foreach (string id in unused) files.Remove(id);
            byte[] current = await File.ReadAllBytesAsync(path, token);
            if (!current.AsSpan().SequenceEqual(before)) throw new IOException("A drawing changed during cleanup. Refresh and try again.");
            await writer.WriteAsync(path, Encoding.UTF8.GetBytes(document.ToJsonString()), token);
            removed += unused.Length;
        }
        return removed;
        }
        finally { protection.Release(); }
    }
}
