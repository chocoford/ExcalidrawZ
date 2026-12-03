using System.Text.Json;
using System.Text.Json.Nodes;
using ExcalidrawZ.Domain.Documents;

namespace ExcalidrawZ.Storage.Documents;

/// <summary>Stages authenticated encrypted replacements before publishing. A journal resumes after interruption.</summary>
public sealed class RecoveryKeyMigration(string journalDirectory, IAtomicDocumentStore writer, LibraryCatalog? catalog = null)
{
    private sealed record Entry(string Path, string Before, string After, string Staged);
    private string Journal => Path.Combine(journalDirectory, "migration.json");
    public bool IsPending => File.Exists(Journal);
    public Task<int> PrepareAsync(IEnumerable<string> roots, string oldKey, string newKey, CancellationToken token = default) =>
        PrepareAsync(roots, oldKey, newKey, [], token);

    public async Task<int> PrepareAsync(IEnumerable<string> roots, string oldKey, string newKey, IEnumerable<string> additionalKeys, CancellationToken token = default)
    {
        if (IsPending) throw new IOException("Finish the previous recovery-key update first.");
        var replacements = new Dictionary<string, (byte[] Bytes, string Original)>(StringComparer.OrdinalIgnoreCase);
        var hashes = new Dictionary<string, (string Hash, long Length)>(StringComparer.OrdinalIgnoreCase);
        var metadata = new Dictionary<string, (byte[] Bytes, JsonNode Root)>(StringComparer.OrdinalIgnoreCase);
        string[] previousKeys = additionalKeys.Prepend(oldKey).Distinct(StringComparer.Ordinal).ToArray();
        foreach (string file in roots.Where(Directory.Exists).SelectMany(root => Directory.EnumerateFiles(root, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint })).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            string extension = Path.GetExtension(file); if (extension is not (".json" or ".excalidraw")) continue;
            byte[] bytes = await File.ReadAllBytesAsync(file, token).ConfigureAwait(false);
            if (LockedContentEnvelope.IsLocked(bytes))
            {
                byte[] replacement = Rewrap(bytes);
                string before = DocumentFileAccess.ComputeVersion(bytes), after = DocumentFileAccess.ComputeVersion(replacement);
                hashes[before] = (after, replacement.LongLength); replacements[file] = (replacement, before);
            }
            else
            {
                JsonNode? rootNode;
                try { rootNode = JsonNode.Parse(bytes); } catch (JsonException) { continue; }
                if (rootNode is not null && extension == ".json") metadata[file] = (bytes, rootNode);
            }
        }
        foreach (var (path, value) in metadata)
        {
            bool changed = Rewrite(value.Root);
            if (changed) replacements[path] = (JsonSerializer.SerializeToUtf8Bytes(value.Root), DocumentFileAccess.ComputeVersion(value.Bytes));
        }
        if (catalog?.CreateMetadataReplacement(RewriteCatalogMetadata) is { } catalogReplacement)
            replacements[catalog.DatabasePath] = (catalogReplacement.Content, catalogReplacement.OriginalVersion);
        Directory.CreateDirectory(journalDirectory); List<Entry> plan = [];
        foreach (var (path, value) in replacements)
        {
            string stage = Guid.NewGuid().ToString("N") + ".staged";
            await writer.WriteAsync(Path.Combine(journalDirectory, stage), value.Bytes, token).ConfigureAwait(false);
            plan.Add(new(Path.GetFullPath(path), value.Original, DocumentFileAccess.ComputeVersion(value.Bytes), stage));
        }
        await writer.WriteAsync(Journal, JsonSerializer.SerializeToUtf8Bytes(plan), token).ConfigureAwait(false); return plan.Count;

        byte[] RewriteCatalogMetadata(byte[] bytes)
        {
            if (LockedContentEnvelope.IsLocked(bytes)) return Rewrap(bytes);
            JsonNode node = JsonNode.Parse(bytes) ?? throw new InvalidDataException("The My Files catalog metadata is invalid.");
            return Rewrite(node) ? JsonSerializer.SerializeToUtf8Bytes(node) : bytes;
        }

        bool Rewrite(JsonNode node)
        {
            bool changed = false;
            if (node is JsonObject obj)
            {
                foreach (var pair in obj.ToArray())
                {
                    if (pair.Value is JsonObject child && child["magic"]?.GetValue<string>() == "EDZENC")
                    { obj[pair.Key] = JsonNode.Parse(Rewrap(JsonSerializer.SerializeToUtf8Bytes(child))); changed = true; }
                    else if (pair.Key is "ContentHash" or "contentHash" or "Sha256" or "sha256" && pair.Value is JsonValue hash && hash.TryGetValue<string>(out var text) && hashes.TryGetValue(text, out var replacement))
                    {
                        obj[pair.Key] = pair.Key is "Sha256" or "sha256" ? replacement.Hash.ToLowerInvariant() : replacement.Hash;
                        if (obj.ContainsKey("ByteCount")) obj["ByteCount"] = replacement.Length;
                        if (obj.ContainsKey("byteCount")) obj["byteCount"] = replacement.Length;
                        if (obj.ContainsKey("Length")) obj["Length"] = replacement.Length;
                        if (obj.ContainsKey("length")) obj["length"] = replacement.Length;
                        changed = true;
                    }
                    else if (pair.Value is JsonObject or JsonArray) changed |= Rewrite(pair.Value);
                }
            }
            else if (node is JsonArray array) foreach (var value in array.OfType<JsonNode>()) changed |= Rewrite(value);
            return changed;
        }

        byte[] Rewrap(byte[] bytes)
        {
            foreach (string key in previousKeys)
                try { return LockedContentEnvelope.Rewrap(bytes, key, newKey); }
                catch (System.Security.Cryptography.CryptographicException) { }
            throw new System.Security.Cryptography.CryptographicException("A protected file needs another recovery key. Unlock all drawings with their original keys before resetting the key.");
        }
    }
    public async Task ResumeAsync(IEnumerable<string> allowedRoots, CancellationToken token = default)
    {
        if (!IsPending) return;
        var plan = JsonSerializer.Deserialize<Entry[]>(await File.ReadAllBytesAsync(Journal, token).ConfigureAwait(false)) ?? throw new InvalidDataException("The recovery-key update journal is damaged.");
        string[] roots = allowedRoots.Select(Path.GetFullPath).ToArray();
        foreach (var item in plan)
        {
            string path = Path.GetFullPath(item.Path);
            if (!roots.Any(root => { string relative = Path.GetRelativePath(root, path); return relative != ".." && !Path.IsPathRooted(relative) && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal); }) ||
                Path.GetFileName(item.Staged) != item.Staged || !item.Staged.EndsWith(".staged", StringComparison.Ordinal)) throw new InvalidDataException("The recovery-key update references an invalid path.");
            string owner = roots.First(root => { string relative = Path.GetRelativePath(root, path); return relative != ".." && !Path.IsPathRooted(relative) && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal); });
            _ = ContainedStoragePath.Resolve(owner, Path.GetRelativePath(owner, path));
            string current = DocumentFileAccess.ComputeVersion(await File.ReadAllBytesAsync(path, token).ConfigureAwait(false));
            if (current == item.After) continue;
            if (current != item.Before) throw new IOException("A protected file changed during recovery-key update. Its contents have been preserved.");
            byte[] replacement = await File.ReadAllBytesAsync(Path.Combine(journalDirectory, item.Staged), token).ConfigureAwait(false);
            if (DocumentFileAccess.ComputeVersion(replacement) != item.After) throw new InvalidDataException("The staged recovery-key update is damaged.");
            await writer.WriteAsync(path, replacement, token).ConfigureAwait(false);
        }
        File.Delete(Journal);
        foreach (var item in plan) File.Delete(Path.Combine(journalDirectory, item.Staged));
    }
}
