using System.Text.Json;

namespace ExcalidrawZ.Storage.Cloud;

public sealed partial class CloudWorkspaceSynchronizer
{
    private string RemoteIndexPath => statePath + ".remote.json";

    // Keep provider metadata separate from the cache's last applied content versions.
    private sealed record RemoteSnapshot(string Location, string RootKey, string Cursor, CloudIndexedItem[] Entries);

    private void InvalidateRemoteIndex()
    {
        if (provider is not ICloudChangeFeed) return;
        try { File.Delete(RemoteIndexPath); }
        catch (DirectoryNotFoundException) { }
    }

    private async Task ReadRemoteTreeAsync(Dictionary<string, CloudItem> files, Dictionary<string, string> folders,
        CancellationToken token)
    {
        if (provider is ICloudChangeFeed feed)
        {
            RemoteSnapshot? cached = null;
            try
            {
                cached = await ReadPublishedJsonAsync<RemoteSnapshot>(RemoteIndexPath, "The remote cloud index is damaged.", token)
                    .ConfigureAwait(false);
                if (cached is not null && (cached.Location != rootId || cached.RootKey is null ||
                    string.IsNullOrEmpty(cached.Cursor) || cached.Entries is null)) cached = null;
            }
            catch (Exception error) when (error is JsonException or InvalidDataException)
            {
                // The remote-only index can be rebuilt without changing the content baseline.
            }

            try
            {
                RemoteSnapshot snapshot;
                try { snapshot = await ReadChangeSnapshotAsync(feed, cached, token).ConfigureAwait(false); }
                catch (Exception error) when (cached is not null && (error is CloudChangeCursorExpiredException or InvalidDataException))
                { snapshot = await ReadChangeSnapshotAsync(feed, null, token).ConfigureAwait(false); }

                BuildRemoteTree(snapshot, files, folders);
                await writer.WriteAsync(RemoteIndexPath, JsonSerializer.SerializeToUtf8Bytes(snapshot), token).ConfigureAwait(false);
                return;
            }
            catch (Exception error) when (error is CloudChangeFeedUnavailableException or CloudChangeCursorExpiredException or InvalidDataException or JsonException)
            {
                // An incomplete or unsupported feed must never look like remote deletions.
                files.Clear();
                folders.Clear();
                folders.Add("", rootId);
                InvalidateRemoteIndex();
            }
        }
        await EnumerateRemoteAsync(rootId, "", files, folders, token).ConfigureAwait(false);
    }

    private async Task<RemoteSnapshot> ReadChangeSnapshotAsync(ICloudChangeFeed feed, RemoteSnapshot? cached, CancellationToken token)
    {
        string rootKey = cached?.RootKey ?? await feed.ResolveRootKeyAsync(rootId, token).ConfigureAwait(false);
        var items = new Dictionary<string, CloudIndexedItem>(StringComparer.Ordinal);
        if (cached is not null)
        {
            foreach (var entry in cached.Entries)
                if (entry?.Item is null || string.IsNullOrEmpty(entry.Key) || !items.TryAdd(entry.Key, entry))
                    throw new InvalidDataException("The remote cloud index has invalid entries.");
        }
        var folderKeys = items.Values.Where(entry => entry.Item.IsFolder)
            .ToLookup(entry => entry.Item.Id, entry => entry.Key, StringComparer.Ordinal);
        HashSet<string> removed = new(StringComparer.Ordinal);
        HashSet<string> visitedCursors = new(StringComparer.Ordinal);
        string? cursor = cached?.Cursor;
        while (true)
        {
            var page = await feed.ReadChangesAsync(rootId, cursor, token).ConfigureAwait(false);
            foreach (var change in page.Changes)
            {
                if (change.Key == rootKey)
                {
                    if (change.Entry is null) throw new CloudChangeFeedUnavailableException();
                    continue;
                }
                if (change.Entry is { } entry && (entry.Item.IsFolder || IsCloudDrawing(entry.Item)))
                {
                    if (entry.Item.IsFolder && folderKeys[entry.Item.Id].Any(key => key != entry.Key))
                        throw new CloudChangeCursorExpiredException();
                    items[change.Key] = entry;
                    removed.Remove(change.Key);
                }
                else
                {
                    items.Remove(change.Key);
                    removed.Add(change.Key);
                }
            }
            if (items.Count > 10_000) throw new InvalidDataException("The remote cloud index exceeds its size limit.");
            cursor = page.Cursor;
            if (!page.HasMore) break;
            if (string.IsNullOrWhiteSpace(cursor) || !visitedCursors.Add(cursor) || visitedCursors.Count > 1000)
                throw new InvalidDataException("The cloud provider returned an invalid continuation.");
        }
        if (string.IsNullOrWhiteSpace(cursor)) throw new InvalidDataException("The cloud provider returned no change cursor.");

        // Process folder tombstones after all pages so a child moved to a new parent survives.
        var children = items.Values.ToLookup(entry => entry.Parent, StringComparer.Ordinal);
        Queue<string> deleted = new(removed);
        while (deleted.TryDequeue(out string? key))
            foreach (var child in children[key])
                if (items.Remove(child.Key)) deleted.Enqueue(child.Key);

        return new(rootId, rootKey, cursor, items.Values.ToArray());
    }

    private static void BuildRemoteTree(RemoteSnapshot snapshot, Dictionary<string, CloudItem> files, Dictionary<string, string> folders)
    {
        var children = snapshot.Entries.ToLookup(entry => entry.Parent, StringComparer.Ordinal);
        Queue<(string Key, string Path, int Depth)> pending = new();
        pending.Enqueue((snapshot.RootKey, "", 0));
        HashSet<string> itemIds = new(StringComparer.Ordinal);
        while (pending.TryDequeue(out var parent))
        {
            foreach (var entry in children[parent.Key])
            {
                var item = entry.Item;
                if (!itemIds.Add(item.Id) || itemIds.Count > 10_000 || parent.Depth > 64)
                    throw new InvalidDataException("The remote cloud index contains a duplicate item or exceeds its limits.");
                string name = CloudResponse.Name(item.Name);
                string path = parent.Path.Length == 0 ? name : parent.Path + "/" + name;
                if (item.IsFolder)
                {
                    if (files.ContainsKey(path) || !folders.TryAdd(path, item.Id))
                        throw new InvalidDataException("The remote cloud index contains overlapping paths.");
                    pending.Enqueue((entry.Key, path, parent.Depth + 1));
                }
                else if (folders.ContainsKey(path) || !files.TryAdd(path, item))
                    throw new InvalidDataException("The remote cloud index contains overlapping paths.");
            }
        }
        if (itemIds.Count != snapshot.Entries.Length)
            throw new InvalidDataException("The remote cloud index has missing parents.");
    }

    private static bool IsCloudDrawing(CloudItem item) => item.Name.EndsWith(".excalidraw", StringComparison.OrdinalIgnoreCase);
}
