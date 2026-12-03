using ExcalidrawZ.Domain.Documents;
using Microsoft.Data.Sqlite;

namespace ExcalidrawZ.Storage.Documents;

public sealed record LibraryTrashItem(Guid Id, string Name, LibraryItemKind Kind, DateTimeOffset DeletedAt, string OriginalPath);

public sealed partial class LibraryCatalog
{
    public string TrashPath => Path.Combine(Path.GetDirectoryName(database)!, "trash");

    private void InitializeTrash(SqliteConnection connection)
    {
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS trash_entries (id TEXT PRIMARY KEY,item_id TEXT NOT NULL,name TEXT NOT NULL,kind INTEGER NOT NULL,
                original_path TEXT NOT NULL,deleted_at INTEGER NOT NULL,restore_path TEXT);
            CREATE TABLE IF NOT EXISTS trash_members (entry_id TEXT NOT NULL REFERENCES trash_entries(id) ON DELETE CASCADE,
                item_id TEXT NOT NULL REFERENCES library_items(id),PRIMARY KEY(entry_id,item_id));
            """);
        foreach (var entry in ReadTrash(connection))
        {
            string payload = TrashPayload(entry.Id);
            string? restoring = ScalarString(connection, "SELECT restore_path FROM trash_entries WHERE id=$id", ("$id", entry.Id.ToString()));
            if (restoring == "@purge")
            {
                string container = ContainedStoragePath.Resolve(TrashPath, entry.Id.ToString("N"));
                try { if (Directory.Exists(container)) Directory.Delete(container, true); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { MarkTrashMembers(connection, entry.Id); continue; }
                Execute(connection, "DELETE FROM item_metadata WHERE item_id IN (SELECT item_id FROM trash_members WHERE entry_id=$id)", ("$id", entry.Id.ToString()));
                Execute(connection, "DELETE FROM trash_entries WHERE id=$id", ("$id", entry.Id.ToString())); continue;
            }
            if (restoring is not null && !Exists(entry.Kind, payload) && Exists(entry.Kind, ContainedStoragePath.Resolve(root, restoring)))
            { RestoreTrashRelationships(connection, entry, ContainedStoragePath.Resolve(root, restoring)); continue; }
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
            using var command = Command(connection, "SELECT kind FROM trash_entries WHERE id=$id", ("$id", entryId.ToString()));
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
            var entry = ReadTrash(connection).SingleOrDefault(item => item.Id == entryId) ?? throw new FileNotFoundException("The Trash item no longer exists.");
            string destination = entry.OriginalPath, directory = Path.GetDirectoryName(destination)!;
            CheckPath(directory); Directory.CreateDirectory(directory);
            string stem = entry.Kind == LibraryItemKind.File ? Path.GetFileNameWithoutExtension(destination) : Path.GetFileName(destination);
            string extension = entry.Kind == LibraryItemKind.File ? Path.GetExtension(destination) : "";
            for (int n = 2; File.Exists(destination) || Directory.Exists(destination); n++) destination = Path.Combine(directory, $"{stem} (restored {n}){extension}");
            Execute(connection, "UPDATE trash_entries SET restore_path=$path WHERE id=$id", ("$path", Relative(destination)), ("$id", entryId.ToString()));
            MoveBytes(entry.Kind, TrashPayload(entryId), destination);
            using (var transaction = connection.BeginTransaction()) { RestoreTrashRelationships(connection, entry, destination); transaction.Commit(); }
            Reload(connection); return destination;
        }
    }

    public void DeleteFromTrash(Guid entryId)
    {
        using var mutation = EnterMutation();
        lock (sync)
        {
            RequireInitialized(); using var connection = Open();
            if (!ReadTrash(connection).Any(item => item.Id == entryId)) return;
            Execute(connection, "UPDATE trash_entries SET restore_path='@purge' WHERE id=$id", ("$id", entryId.ToString()));
            string container = ContainedStoragePath.Resolve(TrashPath, entryId.ToString("N"));
            if (Directory.Exists(container)) Directory.Delete(container, recursive: true);
            Execute(connection, "DELETE FROM item_metadata WHERE item_id IN (SELECT item_id FROM trash_members WHERE entry_id=$id)", ("$id", entryId.ToString()));
            Execute(connection, "DELETE FROM trash_entries WHERE id=$id", ("$id", entryId.ToString()));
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

    private List<LibraryTrashItem> ReadTrash(SqliteConnection connection)
    {
        List<LibraryTrashItem> result = [];
        using var command = Command(connection, "SELECT id,name,kind,deleted_at,original_path FROM trash_entries"); using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            string relative = reader.GetString(4), original = Path.GetFullPath(Path.Combine(root, relative));
            if (Path.IsPathRooted(relative) || !Contains(original)) throw new InvalidDataException("Invalid original Trash location.");
            result.Add(new(Guid.Parse(reader.GetString(0)), reader.GetString(1), (LibraryItemKind)reader.GetInt32(2), new DateTimeOffset(reader.GetInt64(3), TimeSpan.Zero), original));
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
}
