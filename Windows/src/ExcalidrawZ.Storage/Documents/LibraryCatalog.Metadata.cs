using ExcalidrawZ.Domain.Documents;

namespace ExcalidrawZ.Storage.Documents;

public sealed partial class LibraryCatalog
{
    public string DatabasePath => database;

    /// <summary>Stage a complete catalog for the existing recovery-key journal; never rewrite live encrypted blobs incrementally.</summary>
    public (byte[] Content, string OriginalVersion)? CreateMetadataReplacement(Func<byte[], byte[]> transform)
    {
        lock (sync)
        {
            RequireInitialized(); string temporary = database + "." + Guid.NewGuid().ToString("N") + ".staged";
            try
            {
                byte[] original = File.ReadAllBytes(database);
                using var source = Open();
                using var copy = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = temporary, Pooling = false }.ToString());
                copy.Open(); source.BackupDatabase(copy);
                Execute(copy, "PRAGMA secure_delete=ON");
                List<(string Id, string Kind, byte[] Content)> replacements = [];
                using (var command = Command(copy, "SELECT item_id,kind,content FROM item_metadata"))
                using (var reader = command.ExecuteReader())
                    while (reader.Read())
                    {
                        byte[] before = (byte[])reader[2], after = transform(before);
                        if (!before.AsSpan().SequenceEqual(after)) replacements.Add((reader.GetString(0), reader.GetString(1), after));
                    }
                if (replacements.Count == 0) return null;
                using (var transaction = copy.BeginTransaction())
                {
                    foreach (var item in replacements)
                        Execute(copy, "UPDATE item_metadata SET content=$content WHERE item_id=$id AND kind=$kind", ("$content", item.Content), ("$id", item.Id), ("$kind", item.Kind));
                    transaction.Commit();
                }
                copy.Close();
                return (File.ReadAllBytes(temporary), DocumentFileAccess.ComputeVersion(original));
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
    }

    // Legacy sources are imported once. They remain readable backups, but cannot resurrect deleted metadata.
    public void ImportMetadata(string kind, IReadOnlyDictionary<string, byte[]> legacy)
    {
        lock (sync)
        {
            RequireInitialized(); using var connection = Open();
            if (GetState(connection, "metadata:" + kind) is not null) return;
            using var transaction = connection.BeginTransaction();
            foreach (var (path, content) in legacy)
            {
                if (!Contains(path)) continue;
                string key = Key(Relative(path));
                using var command = Command(connection, "SELECT item_id FROM legacy_paths WHERE path_key=$key", ("$key", key));
                string? id = command.ExecuteScalar() as string;
                if (id is null)
                {
                    // Preserve metadata for drawings that were already absent during the first import.
                    if (Find(path) is { } current) id = current.Id.ToString();
                    else id = EnsureItem(connection, path, LibraryItemKind.File, missing: !File.Exists(path)).ToString();
                }
                Execute(connection, "INSERT OR IGNORE INTO item_metadata VALUES($id,$kind,$content)", ("$id", id), ("$kind", kind), ("$content", content));
            }
            SetState(connection, "metadata:" + kind, "1"); transaction.Commit(); Reload(connection);
        }
    }

    public IReadOnlyList<LibraryItemMetadata> ReadMetadata(string kind)
    {
        lock (sync)
        {
            RequireInitialized(); using var connection = Open();
            using var command = Command(connection, """
                SELECT metadata.item_id, item.relative_path, metadata.content
                FROM item_metadata AS metadata JOIN library_items AS item ON item.id=metadata.item_id
                WHERE metadata.kind=$kind AND item.state<>$deleted
                """, ("$kind", kind), ("$deleted", (int)LibraryItemState.Deleted));
            using var reader = command.ExecuteReader(); List<LibraryItemMetadata> result = [];
            while (reader.Read())
            {
                string relative = reader.GetString(1), path = Path.GetFullPath(Path.Combine(root, relative));
                if (Path.IsPathRooted(relative) || !Contains(path))
                    throw new InvalidDataException("The My Files catalog contains a path outside its library.");
                result.Add(new(Guid.Parse(reader.GetString(0)), path, (byte[])reader[2]));
            }
            return result;
        }
    }

    public void ReplaceMetadata(string kind, IReadOnlyDictionary<string, byte[]> values)
    {
        lock (sync)
        {
            RequireInitialized(); using var connection = Open(); using var transaction = connection.BeginTransaction();
            Dictionary<Guid, byte[]> incoming = [];
            foreach (var (path, content) in values)
            {
                if (!Contains(path)) continue;
                using var identity = Command(connection, "SELECT id FROM library_items WHERE path_key=$key", ("$key", Key(Relative(path))));
                if (identity.ExecuteScalar() is not string id)
                    throw new InvalidOperationException("Register the drawing before saving its metadata.");
                incoming.Add(Guid.Parse(id), content);
            }
            List<Guid> previous = [];
            using (var command = Command(connection, "SELECT item_id FROM item_metadata WHERE kind=$kind", ("$kind", kind)))
            using (var reader = command.ExecuteReader())
                while (reader.Read()) previous.Add(Guid.Parse(reader.GetString(0)));
            foreach (Guid id in previous.Where(id => !incoming.ContainsKey(id) && ScalarLong(connection, "SELECT count(*) FROM trash_members WHERE item_id=$id", ("$id", id.ToString())) == 0))
                Execute(connection, "DELETE FROM item_metadata WHERE item_id=$id AND kind=$kind", ("$id", id.ToString()), ("$kind", kind));
            foreach (var (id, content) in incoming)
                Execute(connection, "INSERT INTO item_metadata VALUES($id,$kind,$content) ON CONFLICT(item_id,kind) DO UPDATE SET content=excluded.content WHERE content<>excluded.content",
                    ("$id", id.ToString()), ("$kind", kind), ("$content", content));
            transaction.Commit();
        }
    }

    public void SetRanks(IReadOnlyDictionary<string, long> values)
    {
        lock (sync)
        {
            RequireInitialized(); using var connection = Open(); using var transaction = connection.BeginTransaction();
            foreach (var (path, rank) in values)
            {
                if (rank < 0) throw new ArgumentOutOfRangeException(nameof(values));
                if (Find(path) is { } item) Execute(connection, "UPDATE library_items SET rank=$rank WHERE id=$id", ("$rank", rank), ("$id", item.Id.ToString()));
            }
            transaction.Commit(); Reload(connection);
        }
    }
}
