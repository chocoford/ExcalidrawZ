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

    // The app publishes credentials and journal entries under this same lease.
    // The OS releases it on process exit, so a different window can resume interrupted work.
    public async Task<IDisposable> AcquireLeaseAsync(CancellationToken token = default)
    {
        Directory.CreateDirectory(journalDirectory);
        string path = ContainedStoragePath.Resolve(journalDirectory, "migration.lock");
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException error) when ((error.HResult & 0xffff) is 32 or 33 ||
                !OperatingSystem.IsWindows() && (error.HResult & 0xffff) == 11)
            { await Task.Delay(100, token).ConfigureAwait(false); }
        }
    }

    public Task<int> PrepareAsync(IEnumerable<string> roots, string oldKey, string newKey, CancellationToken token = default) =>
        PrepareAsync(roots, oldKey, newKey, [], token);

    public async Task<int> PrepareAsync(IEnumerable<string> roots, string oldKey, string newKey, IEnumerable<string> additionalKeys, CancellationToken token = default)
    {
        if (IsPending) throw new IOException("Finish the previous recovery-key update first.");
        var replacements = new Dictionary<string, (byte[] Bytes, string Original)>(StringComparer.OrdinalIgnoreCase);
        var rewrapped = new Dictionary<string, (byte[] Bytes, string Hash)>(StringComparer.OrdinalIgnoreCase);
        var metadata = new Dictionary<string, (byte[] Bytes, JsonNode Root)>(StringComparer.OrdinalIgnoreCase);
        string[] previousKeys = additionalKeys.Prepend(oldKey).Distinct(StringComparer.Ordinal).ToArray();
        foreach (string file in roots.Where(Directory.Exists).SelectMany(root => Directory.EnumerateFiles(root, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint })).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            string extension = Path.GetExtension(file);
            bool json = extension.Equals(".json", StringComparison.OrdinalIgnoreCase);
            if (!json && !extension.Equals(".excalidraw", StringComparison.OrdinalIgnoreCase)) continue;
            byte[] bytes = await File.ReadAllBytesAsync(file, token).ConfigureAwait(false);
            if (LockedContentEnvelope.IsLocked(bytes))
            {
                string before = DocumentFileAccess.ComputeVersion(bytes);
                if (!rewrapped.TryGetValue(before, out var replacement))
                {
                    // Several snapshots can refer to the same original hash. Rewrapping generates
                    // a fresh salt and nonce, so reuse one replacement for every copy of these bytes.
                    byte[] updated = Rewrap(bytes);
                    replacement = (updated, DocumentFileAccess.ComputeVersion(updated));
                    rewrapped.Add(before, replacement);
                }
                replacements[file] = (replacement.Bytes, before);
            }
            else
            {
                JsonNode? rootNode;
                try { rootNode = JsonNode.Parse(bytes); } catch (JsonException) { continue; }
                if (rootNode is not null && json) metadata[file] = (bytes, rootNode);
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
                    if (pair.Value is JsonObject child && child["magic"] is JsonValue kind &&
                        kind.TryGetValue<string>(out var magic) && magic == "EDZENC")
                    { obj[pair.Key] = JsonNode.Parse(Rewrap(JsonSerializer.SerializeToUtf8Bytes(child))); changed = true; }
                    else if (pair.Key is "ContentHash" or "contentHash" or "Sha256" or "sha256" && pair.Value is JsonValue hash && hash.TryGetValue<string>(out var text) && rewrapped.TryGetValue(text, out var replacement))
                    {
                        obj[pair.Key] = pair.Key is "Sha256" or "sha256" ? replacement.Hash.ToLowerInvariant() : replacement.Hash;
                        if (obj.ContainsKey("ByteCount")) obj["ByteCount"] = replacement.Bytes.LongLength;
                        if (obj.ContainsKey("byteCount")) obj["byteCount"] = replacement.Bytes.LongLength;
                        if (obj.ContainsKey("Length")) obj["Length"] = replacement.Bytes.LongLength;
                        if (obj.ContainsKey("length")) obj["length"] = replacement.Bytes.LongLength;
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
    public Task ResumeAsync(IEnumerable<string> allowedRoots, CancellationToken token = default) =>
        ResumeAsync(allowedRoots, publishRecoveryKey: null, token);

    public async Task ResumeAsync(IEnumerable<string> allowedRoots, Action? publishRecoveryKey, CancellationToken token = default)
    {
        if (!IsPending) return;
        // Preserve the caller's context for the credential-store callback.
        var plan = await ApplyStagedEntriesAsync(allowedRoots, token);
        token.ThrowIfCancellationRequested();
        publishRecoveryKey?.Invoke();
        File.Delete(Journal);
        foreach (var item in plan)
        {
            try { File.Delete(ContainedStoragePath.Resolve(journalDirectory, item.Staged)); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { System.Diagnostics.Debug.WriteLine(error.Message); }
        }
    }

    private async Task<Entry[]> ApplyStagedEntriesAsync(IEnumerable<string> allowedRoots, CancellationToken token)
    {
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
            byte[] replacement = await File.ReadAllBytesAsync(ContainedStoragePath.Resolve(journalDirectory, item.Staged), token).ConfigureAwait(false);
            if (DocumentFileAccess.ComputeVersion(replacement) != item.After) throw new InvalidDataException("The staged recovery-key update is damaged.");
            if (writer is AtomicFileDocumentStore)
                await AtomicFileDocumentStore.ReplaceExistingAsync(path, replacement, item.Before, token).ConfigureAwait(false);
            else await writer.WriteAsync(path, replacement, token).ConfigureAwait(false);
        }
        return plan;
    }
}
