using ExcalidrawZ.Domain.Documents;
using Microsoft.Data.Sqlite;

namespace ExcalidrawZ.Storage.Documents;

public sealed record LibraryTrashItem(Guid Id, string Name, LibraryItemKind Kind, DateTimeOffset DeletedAt, string OriginalPath, bool IsPurging = false);

public sealed partial class LibraryCatalog
{
    private const string TrashPurgeMarker = "@purge";
    public string TrashPath => Path.Combine(Path.GetDirectoryName(database)!, "trash");

    private void InitializeTrash(SqliteConnection connection)
    {
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS trash_entries (id TEXT PRIMARY KEY,item_id TEXT NOT NULL,name TEXT NOT NULL,kind INTEGER NOT NULL,
                original_path TEXT NOT NULL,deleted_at INTEGER NOT NULL,restore_path TEXT);
            CREATE TABLE IF NOT EXISTS trash_members (entry_id TEXT NOT NULL REFERENCES trash_entries(id) ON DELETE CASCADE,
                item_id TEXT NOT NULL REFERENCES library_items(id),PRIMARY KEY(entry_id,item_id));
            CREATE TABLE IF NOT EXISTS trash_history_cleanup (content_id TEXT PRIMARY KEY);
            """);
        foreach (var entry in ReadTrash(connection))
        {
            string payload = TrashPayload(entry.Id);
            if (entry.IsPurging)
            {
                try { DeleteTrashPayload(entry.Id); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { MarkTrashMembers(connection, entry.Id); continue; }
                CompleteTrashPurge(connection, entry.Id, ReadHistoryContentIds(connection, entry.Id));
                continue;
            }
            if (RestoredTrashDestination(connection, entry) is { } restored)
            { RestoreTrashRelationships(connection, entry, restored); continue; }
            if (Exists(entry.Kind, payload)) MarkTrashMembers(connection, entry.Id);
            else Execute(connection, "DELETE FROM trash_entries WHERE id=$id", ("$id", entry.Id.ToString()));
        }
    }

    public IReadOnlyList<LibraryTrashItem> TrashItems()
    {
        lock (sync) { RequireInitialized(); using var connection = Open(); return ReadTrash(connection).OrderByDescending(item => item.DeletedAt).ToArray(); }
    }

    /// <summary>Resolve retained bytes only for a current Trash entry; never use its original path.</summary>
    public string TrashContentPath(Guid entryId)
    {
        lock (sync)
        {
            RequireInitialized(); using var connection = Open();
            using var command = Command(connection,
                "SELECT kind FROM trash_entries WHERE id=$id AND (restore_path IS NULL OR restore_path <> $purge)",
                ("$id", entryId.ToString()), ("$purge", TrashPurgeMarker));
            if (command.ExecuteScalar() is not long kind) throw new FileNotFoundException("The deleted item no longer exists.");
            string path = TrashPayload(entryId);
            if (!Exists((LibraryItemKind)kind, path)) throw new FileNotFoundException("The deleted item's retained content is unavailable.");
            return path;
        }
    }

    public LibraryTrashItem MoveToTrash(string path)
    {
        using var mutation = EnterMutation();
        lock (sync)
        {
            RequireInitialized(); CheckPath(path);
            LibraryItem item = Find(path) ?? throw new FileNotFoundException("The library item no longer exists.", path);
            if (item.Role is not null) throw new InvalidOperationException("The built-in group cannot be moved to Trash.");
            Guid id = Guid.NewGuid(); var entry = new LibraryTrashItem(id, item.Name, item.Kind, DateTimeOffset.UtcNow, item.Path);
            string payload = TrashPayload(id); Directory.CreateDirectory(Path.GetDirectoryName(payload)!);
            using var connection = Open();
            using (var transaction = connection.BeginTransaction())
            {
                Execute(connection, "INSERT INTO trash_entries VALUES($id,$item,$name,$kind,$original,$time,NULL)",
                    ("$id", id.ToString()), ("$item", item.Id.ToString()), ("$name", item.Name), ("$kind", (int)item.Kind), ("$original", Relative(item.Path)), ("$time", entry.DeletedAt.UtcTicks));
                foreach (var member in items.Values.Where(member => member.State != LibraryItemState.Deleted && IsUnder(member.Path, item.Path)))
                    Execute(connection, "INSERT INTO trash_members VALUES($entry,$item)", ("$entry", id.ToString()), ("$item", member.Id.ToString()));
                transaction.Commit();
            }
            try { MoveBytes(item.Kind, item.Path, payload); }
            catch { Execute(connection, "DELETE FROM trash_entries WHERE id=$id", ("$id", id.ToString())); throw; }
            using (var transaction = connection.BeginTransaction()) { MarkTrashMembers(connection, id); transaction.Commit(); }
            Reload(connection); return entry;
        }
    }

    public string RestoreFromTrash(Guid entryId)
    {
        using var mutation = EnterMutation();
        lock (sync)
        {
            RequireInitialized(); using var connection = Open();
            var entry = ReadTrash(connection, entryId).SingleOrDefault() ?? throw new FileNotFoundException("The Trash item no longer exists.");
            if (entry.IsPurging) throw new InvalidOperationException("This item is already being permanently deleted.");
            if (RestoredTrashDestination(connection, entry) is { } restored)
            {
                CommitTrashRestore(connection, entry, restored);
                return restored;
            }
            string destination = entry.OriginalPath, directory = Path.GetDirectoryName(destination)!;
            CheckPath(directory); Directory.CreateDirectory(directory);
            string stem = entry.Kind == LibraryItemKind.File ? Path.GetFileNameWithoutExtension(destination) : Path.GetFileName(destination);
            string extension = entry.Kind == LibraryItemKind.File ? Path.GetExtension(destination) : "";
            for (int n = 2; File.Exists(destination) || Directory.Exists(destination); n++) destination = Path.Combine(directory, $"{stem} (restored {n}){extension}");
            Execute(connection, "UPDATE trash_entries SET restore_path=$path WHERE id=$id", ("$path", Relative(destination)), ("$id", entryId.ToString()));
            MoveBytes(entry.Kind, TrashPayload(entryId), destination);
            CommitTrashRestore(connection, entry, destination);
            return destination;
        }
    }

    public void DeleteFromTrash(Guid entryId)
    {
        using var mutation = EnterMutation();
        lock (sync)
        {
            RequireInitialized(); using var connection = Open();
            if (ReadTrash(connection, entryId).SingleOrDefault() is not { } entry) return;
            if (RestoredTrashDestination(connection, entry) is { } restored)
            {
                CommitTrashRestore(connection, entry, restored);
                throw new InvalidOperationException("This item has already been recovered.");
            }
            var snapshots = ReadHistoryContentIds(connection, entryId);
            Execute(connection, "UPDATE trash_entries SET restore_path=$purge WHERE id=$id", ("$id", entryId.ToString()), ("$purge", TrashPurgeMarker));
            DeleteTrashPayload(entryId);
            using var transaction = connection.BeginTransaction();
            CompleteTrashPurge(connection, entryId, snapshots);
            transaction.Commit();
        }
    }

    private void DeleteTrashPayload(Guid entryId)
    {
        string container = ContainedStoragePath.Resolve(TrashPath, entryId.ToString("N"));
        if (Directory.Exists(container)) Directory.Delete(container, recursive: true);
    }

    private string? RestoredTrashDestination(SqliteConnection connection, LibraryTrashItem entry)
    {
        if (entry.IsPurging || Exists(entry.Kind, TrashPayload(entry.Id))) return null;
        string? relative = ScalarString(connection, "SELECT restore_path FROM trash_entries WHERE id=$id", ("$id", entry.Id.ToString()));
        if (relative is null) return null;
        string destination = ContainedStoragePath.Resolve(root, relative);
        return Exists(entry.Kind, destination) ? destination : null;
    }

    private void CommitTrashRestore(SqliteConnection connection, LibraryTrashItem entry, string destination)
    {
        using (var transaction = connection.BeginTransaction())
        {
            RestoreTrashRelationships(connection, entry, destination);
            transaction.Commit();
        }
        Reload(connection);
    }

    private static void CompleteTrashPurge(SqliteConnection connection, Guid entryId, IReadOnlySet<Guid> snapshots)
    {
        foreach (Guid id in snapshots)
            Execute(connection, "INSERT OR IGNORE INTO trash_history_cleanup VALUES($id)", ("$id", id.ToString()));
        Execute(connection, "DELETE FROM item_metadata WHERE item_id IN (SELECT item_id FROM trash_members WHERE entry_id=$id)", ("$id", entryId.ToString()));
        Execute(connection, "DELETE FROM trash_entries WHERE id=$id", ("$id", entryId.ToString()));
    }

    internal IReadOnlySet<Guid> PendingTrashHistoryCleanup()
    {
        lock (sync)
        {
            RequireInitialized(); using var connection = Open();
            using var command = Command(connection, "SELECT content_id FROM trash_history_cleanup");
            using var reader = command.ExecuteReader();
            HashSet<Guid> ids = [];
            while (reader.Read()) ids.Add(Guid.Parse(reader.GetString(0)));
            return ids;
        }
    }

    internal void AcknowledgeTrashHistoryCleanup(IReadOnlySet<Guid> snapshots)
    {
        using var mutation = EnterMutation();
        lock (sync)
        {
            RequireInitialized(); using var connection = Open(); using var transaction = connection.BeginTransaction();
            foreach (Guid id in snapshots)
                Execute(connection, "DELETE FROM trash_history_cleanup WHERE content_id=$id", ("$id", id.ToString()));
            transaction.Commit();
        }
    }

    private string TrashPayload(Guid id) => ContainedStoragePath.Resolve(TrashPath, Path.Combine(id.ToString("N"), "content.excalidraw"));
    private static void MarkTrashMembers(SqliteConnection connection, Guid id) => Execute(connection,
        "UPDATE library_items SET state=2,path_key=NULL WHERE id IN (SELECT item_id FROM trash_members WHERE entry_id=$id)", ("$id", id.ToString()));

    private void RestoreTrashRelationships(SqliteConnection connection, LibraryTrashItem entry, string destination)
    {
        List<LibraryItem> members = [];
        using (var command = Command(connection, "SELECT item_id FROM trash_members WHERE entry_id=$id", ("$id", entry.Id.ToString())))
        using (var reader = command.ExecuteReader())
        {
            var all = ReadItems(connection).ToDictionary(item => item.Id);
            while (reader.Read()) members.Add(all[Guid.Parse(reader.GetString(0))]);
        }
        Guid parent = EnsureItem(connection, Path.GetDirectoryName(destination)!, LibraryItemKind.Group);
        foreach (var member in members.OrderBy(member => member.Path.Length))
        {
            bool isRoot = member.Path.Equals(entry.OriginalPath, StringComparison.OrdinalIgnoreCase);
            string target = isRoot ? destination : Path.Combine(destination, Path.GetRelativePath(entry.OriginalPath, member.Path));
            string relative = Relative(target);
            Execute(connection, "UPDATE library_items SET state=2,path_key=NULL WHERE path_key=$key AND id<>$id", ("$key", Key(relative)), ("$id", member.Id.ToString()));
            string name = isRoot && !target.Equals(entry.OriginalPath, StringComparison.OrdinalIgnoreCase)
                ? member.Kind == LibraryItemKind.File ? Path.GetFileNameWithoutExtension(target) : Path.GetFileName(target) : member.Name;
            Execute(connection, "UPDATE library_items SET state=0,relative_path=$path,path_key=$key,parent_id=$parent,name=$name WHERE id=$id", ("$path", relative),
                ("$key", Key(relative)), ("$parent", (isRoot ? parent : member.ParentId)!.ToString()), ("$name", name), ("$id", member.Id.ToString()));
        }
        Execute(connection, "DELETE FROM trash_entries WHERE id=$id", ("$id", entry.Id.ToString()));
    }

    private List<LibraryTrashItem> ReadTrash(SqliteConnection connection, Guid? id = null)
    {
        List<LibraryTrashItem> result = [];
        using var command = Command(connection, """
            SELECT id,name,kind,deleted_at,original_path,restore_path=$purge FROM trash_entries
            WHERE $id IS NULL OR id=$id
            """, ("$purge", TrashPurgeMarker), ("$id", id?.ToString()));
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            string relative = reader.GetString(4), original = Path.GetFullPath(Path.Combine(root, relative));
            if (Path.IsPathRooted(relative) || !Contains(original)) throw new InvalidDataException("Invalid original Trash location.");
            result.Add(new(Guid.Parse(reader.GetString(0)), reader.GetString(1), (LibraryItemKind)reader.GetInt32(2),
                new DateTimeOffset(reader.GetInt64(3), TimeSpan.Zero), original, !reader.IsDBNull(5) && reader.GetBoolean(5)));
        }
        return result;
    }

    private static string? ScalarString(SqliteConnection connection, string sql, params (string Name, object? Value)[] args)
    { using var command = Command(connection, sql, args); return command.ExecuteScalar() as string; }

    public IReadOnlySet<Guid> HistoryContentIds(Guid? trashEntry = null)
    {
        lock (sync)
        {
            RequireInitialized(); using var connection = Open();
            return ReadHistoryContentIds(connection, trashEntry);
        }
    }

    private static HashSet<Guid> ReadHistoryContentIds(SqliteConnection connection, Guid? trashEntry)
    {
        string sql = "SELECT content FROM item_metadata WHERE kind='history'" + (trashEntry is null ? "" : " AND item_id IN (SELECT item_id FROM trash_members WHERE entry_id=$entry)");
        using var command = trashEntry is null ? Command(connection, sql) : Command(connection, sql, ("$entry", trashEntry.ToString()));
        using var reader = command.ExecuteReader(); HashSet<Guid> ids = [];
        while (reader.Read())
        {
            using var json = System.Text.Json.JsonDocument.Parse((byte[])reader[0]);
            foreach (var checkpoint in json.RootElement.EnumerateArray())
                if (checkpoint.TryGetProperty("contentId", out var id) || checkpoint.TryGetProperty("ContentId", out id)) ids.Add(id.GetGuid());
        }
        return ids;
    }
}
