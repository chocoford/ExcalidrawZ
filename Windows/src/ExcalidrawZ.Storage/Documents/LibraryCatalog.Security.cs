using ExcalidrawZ.Domain.Documents;

namespace ExcalidrawZ.Storage.Documents;

public sealed record LibraryContentFile(Guid ItemId, string Path, string Name, DateTimeOffset UpdatedAt, Guid? TrashEntryId = null);

public sealed partial class LibraryCatalog
{
    // Resolve retained content by identity, including members of a deleted group. The
    // original pathname may already have been reused by an unrelated live drawing.
    public IReadOnlyList<LibraryContentFile> ContentFilesIncludingTrash()
    {
        lock (sync)
        {
            RequireInitialized();
            List<LibraryContentFile> result = items.Values.Where(item => item.Kind == LibraryItemKind.File && item.State == LibraryItemState.Active)
                .Select(item => new LibraryContentFile(item.Id, ContainedStoragePath.Resolve(root, item.RelativePath), item.Name, item.UpdatedAt)).ToList();
            using var connection = Open();
            foreach (var entry in ReadTrash(connection))
            {
                using var command = Command(connection, "SELECT item_id FROM trash_members WHERE entry_id=$id", ("$id", entry.Id.ToString()));
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    if (!items.TryGetValue(Guid.Parse(reader.GetString(0)), out var item) || item.Kind != LibraryItemKind.File) continue;
                    string relative = item.Path.Equals(entry.OriginalPath, StringComparison.OrdinalIgnoreCase)
                        ? "content.excalidraw" : Path.Combine("content.excalidraw", Path.GetRelativePath(entry.OriginalPath, item.Path));
                    string path = ContainedStoragePath.Resolve(TrashPath, Path.Combine(entry.Id.ToString("N"), relative));
                    result.Add(new(item.Id, path, item.Name, item.UpdatedAt, entry.Id));
                }
            }
            return result;
        }
    }

    public byte[]? ReadItemMetadata(Guid itemId, string kind)
    {
        lock (sync)
        {
            RequireInitialized(); using var connection = Open();
            using var command = Command(connection, "SELECT content FROM item_metadata WHERE item_id=$id AND kind=$kind", ("$id", itemId.ToString()), ("$kind", kind));
            return command.ExecuteScalar() as byte[];
        }
    }

    public void WriteItemMetadata(Guid itemId, string kind, byte[] content)
    {
        lock (sync)
        {
            RequireInitialized();
            if (!items.ContainsKey(itemId)) throw new FileNotFoundException("The drawing no longer exists.");
            using var connection = Open();
            Execute(connection, "INSERT INTO item_metadata VALUES($id,$kind,$content) ON CONFLICT(item_id,kind) DO UPDATE SET content=excluded.content",
                ("$id", itemId.ToString()), ("$kind", kind), ("$content", content));
        }
    }

    public void DeleteProtectedFile(LibraryContentFile expected, string version)
    {
        using var mutation = EnterMutation();
        lock (sync)
        {
            LibraryContentFile current = ContentFilesIncludingTrash().SingleOrDefault(file => file.ItemId == expected.ItemId)
                ?? throw new IOException("The locked content changed. Review it again before deleting.");
            if (current.Path != expected.Path) throw new IOException("The locked content moved. Review it again before deleting.");
            byte[] bytes = File.ReadAllBytes(current.Path);
            if (!LockedContentEnvelope.IsLocked(bytes) || DocumentFileAccess.ComputeVersion(bytes) != version)
                throw new IOException("The locked content changed. Review it again before deleting.");
            File.Delete(current.Path);
            using var connection = Open(); using var transaction = connection.BeginTransaction();
            Execute(connection, "PRAGMA secure_delete=ON");
            Execute(connection, "DELETE FROM item_metadata WHERE item_id=$id", ("$id", current.ItemId.ToString()));
            Execute(connection, "DELETE FROM trash_members WHERE item_id=$id", ("$id", current.ItemId.ToString()));
            Execute(connection, "UPDATE library_items SET state=2,path_key=NULL WHERE id=$id", ("$id", current.ItemId.ToString()));
            if (current.TrashEntryId is { } trash && ScalarLong(connection, "SELECT count(*) FROM trash_members WHERE entry_id=$id", ("$id", trash.ToString())) == 0)
                Execute(connection, "DELETE FROM trash_entries WHERE id=$id", ("$id", trash.ToString()));
            transaction.Commit(); Reload(connection);
        }
    }
}
