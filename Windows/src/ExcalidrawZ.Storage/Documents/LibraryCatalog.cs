using System.Globalization;
using ExcalidrawZ.Domain.Documents;
using Microsoft.Data.Sqlite;

namespace ExcalidrawZ.Storage.Documents;

/// <summary>Authoritative identities and relationships for My Files. Drawing bytes stay in external files.</summary>
public sealed partial class LibraryCatalog(string rootPath, string databasePath)
{
    private readonly object sync = new();
    private readonly string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootPath));
    private readonly string database = Path.GetFullPath(databasePath);
    private Dictionary<Guid, LibraryItem> items = [];
    private Dictionary<string, LibraryItem> paths = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<Guid, LibraryItem[]> children = [];
    private bool initialized;
    public string RootPath => root;
    public bool IsInitialized { get { lock (sync) return initialized; } }

    public bool Contains(string path)
    {
        string relative = Path.GetRelativePath(root, Path.GetFullPath(path));
        return relative == "." || !Path.IsPathRooted(relative) && relative != ".." &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    public void Initialize(string defaultName = "default", IReadOnlyDictionary<string, long>? legacyRanks = null)
    {
        using var mutation = EnterMutation();
        lock (sync)
        {
            if (initialized) return;
            if (Contains(database)) throw new InvalidOperationException("Keep the catalog outside the drawing content folder.");
            Directory.CreateDirectory(root);
            Directory.CreateDirectory(Path.Combine(root, "default"));
            Directory.CreateDirectory(Path.GetDirectoryName(database)!);
            using SqliteConnection connection = Open();
            long version = ScalarLong(connection, "PRAGMA user_version");
            if (version is < 0 or > 1) throw new InvalidDataException("The My Files catalog version is not supported. Its data has not been replaced.");
            using var transaction = connection.BeginTransaction();
            Execute(connection, """
                CREATE TABLE IF NOT EXISTS library_items (
                  id TEXT PRIMARY KEY, parent_id TEXT REFERENCES library_items(id), kind INTEGER NOT NULL,
                  name TEXT NOT NULL, relative_path TEXT NOT NULL, path_key TEXT UNIQUE,
                  role TEXT, state INTEGER NOT NULL DEFAULT 0, created_at INTEGER NOT NULL,
                  updated_at INTEGER NOT NULL, rank INTEGER);
                CREATE UNIQUE INDEX IF NOT EXISTS library_roles ON library_items(role) WHERE role IS NOT NULL;
                CREATE INDEX IF NOT EXISTS library_parents ON library_items(parent_id,state);
                CREATE TABLE IF NOT EXISTS item_metadata (
                  item_id TEXT NOT NULL REFERENCES library_items(id), kind TEXT NOT NULL, content BLOB NOT NULL,
                  PRIMARY KEY(item_id,kind));
                CREATE TABLE IF NOT EXISTS catalog_state (key TEXT PRIMARY KEY, value TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS legacy_paths (path_key TEXT PRIMARY KEY, item_id TEXT NOT NULL REFERENCES library_items(id));
                CREATE TABLE IF NOT EXISTS pending_moves (id TEXT PRIMARY KEY, item_id TEXT NOT NULL REFERENCES library_items(id),
                  source TEXT NOT NULL, destination TEXT NOT NULL, staging TEXT);
                PRAGMA user_version=1;
                """);
            EnsureItem(connection, root, LibraryItemKind.Group, "My Files", "root");
            EnsureItem(connection, Path.Combine(root, "default"), LibraryItemKind.Group,
                LibraryGroupDisplayNames.NormalizeDefaultName(defaultName), "default");
            RecoverMoves(connection);
            InitializeTrash(connection);
            Reconcile(connection);
            if (GetState(connection, "legacy-identities") is null)
            {
                Execute(connection, "INSERT OR IGNORE INTO legacy_paths SELECT path_key,id FROM library_items WHERE path_key IS NOT NULL");
                foreach (var (path, rank) in legacyRanks ?? new Dictionary<string, long>())
                    if (Contains(path) && rank >= 0) Execute(connection, "UPDATE library_items SET rank=$rank WHERE path_key=$path", ("$rank", rank), ("$path", Key(Relative(path))));
                SetState(connection, "legacy-identities", "1");
            }
            transaction.Commit();
            Reload(connection);
            File.WriteAllText(database + ".initialized", "1");
            initialized = true;
        }
    }

    public void Reconcile()
    {
        using var mutation = EnterMutation();
        lock (sync)
        {
            RequireInitialized();
            using var connection = Open(); using var transaction = connection.BeginTransaction();
            RecoverMoves(connection); InitializeTrash(connection); Reconcile(connection); transaction.Commit(); Reload(connection);
        }
    }

    public IReadOnlyList<LibraryItem> AllItems(bool includeInactive = false)
    {
        lock (sync) { RequireInitialized(); return items.Values.Where(item => item.Role != "root" &&
            (includeInactive || item.State == LibraryItemState.Active)).ToArray(); }
    }

    public LibraryItem? Find(string path)
    {
        lock (sync) { RequireInitialized(); return paths.GetValueOrDefault(Path.GetFullPath(path)); }
    }

    public LibraryItem? Find(Guid id) { lock (sync) { RequireInitialized(); return items.GetValueOrDefault(id); } }
    public IReadOnlyList<LibraryItem> Children(string path)
    {
        lock (sync) { RequireInitialized(); return Find(path) is { } parent ? children.GetValueOrDefault(parent.Id, []) : []; }
    }

    public LibraryItem RegisterFile(string path) => Register(path, LibraryItemKind.File);
    public LibraryItem RegisterGroup(string path) => Register(path, LibraryItemKind.Group);

    private LibraryItem Register(string path, LibraryItemKind kind)
    {
        lock (sync)
        {
            RequireInitialized(); CheckPath(path);
            if (kind == LibraryItemKind.File ? !File.Exists(path) : !Directory.Exists(path)) throw new FileNotFoundException("The library item does not exist.", path);
            using var connection = Open(); using var transaction = connection.BeginTransaction();
            Guid id = EnsureItem(connection, path, kind); transaction.Commit(); Reload(connection); return items[id];
        }
    }

    public void RenameDefaultGroup(string name)
    {
        string valid = LibraryGroupDisplayNames.Validate(name);
        lock (sync)
        {
            RequireInitialized(); using var connection = Open();
            Execute(connection, "UPDATE library_items SET name=$name,updated_at=$time WHERE role='default'", ("$name", valid), ("$time", DateTimeOffset.UtcNow.UtcTicks));
            Reload(connection);
        }
    }

    private void Reconcile(SqliteConnection connection)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
        foreach (string folder in Directory.EnumerateDirectories(root, "*", options)) EnsureItem(connection, folder, LibraryItemKind.Group);
        foreach (string file in Directory.EnumerateFiles(root, "*.excalidraw", options)) EnsureItem(connection, file, LibraryItemKind.File);
        foreach (LibraryItem item in ReadItems(connection).Where(item => item.Role != "root" && item.State == LibraryItemState.Active))
            if (!(item.Kind == LibraryItemKind.File ? File.Exists(item.Path) : Directory.Exists(item.Path)))
                Execute(connection, "UPDATE library_items SET state=1 WHERE id=$id", ("$id", item.Id.ToString()));
    }

    private Guid EnsureItem(SqliteConnection connection, string path, LibraryItemKind kind, string? name = null, string? role = null, bool missing = false)
    {
        string relative = Relative(path), key = Key(relative);
        using (var command = Command(connection, "SELECT id,kind,role FROM library_items WHERE path_key=$path", ("$path", key)))
        using (var reader = command.ExecuteReader())
            if (reader.Read())
            {
                Guid id = Guid.Parse(reader.GetString(0));
                if (reader.GetInt32(1) != (int)kind) throw new InvalidDataException("A library identity has changed its item type.");
                reader.Close();
                Execute(connection, "UPDATE library_items SET state=$state,updated_at=$time WHERE id=$id",
                    ("$state", missing ? 1 : 0), ("$time", LastWrite(path, kind)), ("$id", id.ToString()));
                return id;
            }
        Guid? parent = relative.Length == 0 ? null : EnsureItem(connection, Path.GetDirectoryName(Path.GetFullPath(path))!, LibraryItemKind.Group,
            missing: !Directory.Exists(Path.GetDirectoryName(path)));
        Guid created = Guid.NewGuid();
        Execute(connection, "INSERT INTO library_items VALUES($id,$parent,$kind,$name,$relative,$key,$role,$state,$created,$updated,NULL)",
            ("$id", created.ToString()), ("$parent", parent?.ToString()), ("$kind", (int)kind),
            ("$name", name ?? (kind == LibraryItemKind.File ? Path.GetFileNameWithoutExtension(path) : Path.GetFileName(path))),
            ("$relative", relative), ("$key", key), ("$role", role), ("$state", missing ? 1 : 0),
            ("$created", DateTimeOffset.UtcNow.UtcTicks), ("$updated", LastWrite(path, kind)));
        return created;
    }

    private List<LibraryItem> ReadItems(SqliteConnection connection)
    {
        List<LibraryItem> result = [];
        using var command = Command(connection, "SELECT id,parent_id,kind,name,relative_path,role,state,created_at,updated_at,rank FROM library_items");
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            string relative = reader.GetString(4), path = Path.GetFullPath(Path.Combine(root, relative));
            if (Path.IsPathRooted(relative) || !Contains(path)) throw new InvalidDataException("The My Files catalog contains a path outside its library.");
            if (!Enum.IsDefined((LibraryItemKind)reader.GetInt32(2)) || !Enum.IsDefined((LibraryItemState)reader.GetInt32(6)))
                throw new InvalidDataException("The My Files catalog contains an invalid item.");
            result.Add(new(Guid.Parse(reader.GetString(0)), reader.IsDBNull(1) ? null : Guid.Parse(reader.GetString(1)),
                (LibraryItemKind)reader.GetInt32(2), reader.GetString(3), relative, path, reader.IsDBNull(5) ? null : reader.GetString(5),
                (LibraryItemState)reader.GetInt32(6), new(reader.GetInt64(7), TimeSpan.Zero), new(reader.GetInt64(8), TimeSpan.Zero),
                reader.IsDBNull(9) ? null : reader.GetInt64(9)));
        }
        var byId = result.ToDictionary(item => item.Id);
        foreach (LibraryItem item in result)
        {
            if (item.State != LibraryItemState.Deleted) CheckPath(item.Path);
            if (item.Id == Guid.Empty || string.IsNullOrWhiteSpace(item.Name) || item.Rank < 0 ||
                item.ParentId is { } parent && (!byId.TryGetValue(parent, out var group) || group.Kind != LibraryItemKind.Group ||
                    item.State != LibraryItemState.Deleted && !string.Equals(Path.GetDirectoryName(item.Path), group.Path, StringComparison.OrdinalIgnoreCase)) ||
                item.ParentId is null && (item.Role != "root" || item.RelativePath.Length != 0))
                throw new InvalidDataException("The My Files catalog contains invalid relationships.");
        }
        return result;
    }

    private void Reload(SqliteConnection connection)
    {
        items = ReadItems(connection).ToDictionary(item => item.Id);
        paths = items.Values.Where(item => item.State != LibraryItemState.Deleted).ToDictionary(item => item.Path, StringComparer.OrdinalIgnoreCase);
        children = items.Values.Where(item => item.ParentId is not null && item.State == LibraryItemState.Active)
            .GroupBy(item => item.ParentId!.Value).ToDictionary(group => group.Key, group => group.ToArray());
    }

    private SqliteConnection Open()
    {
        if ((initialized || File.Exists(database + ".initialized")) && !File.Exists(database))
            throw new IOException("The My Files catalog is missing. Restore catalog.sqlite3 before continuing; existing drawings have been preserved.");
        SqliteConnection connection = new(new SqliteConnectionStringBuilder { DataSource = database, ForeignKeys = true, Pooling = false, DefaultTimeout = 5 }.ToString());
        try { connection.Open(); Execute(connection, "PRAGMA synchronous=FULL; PRAGMA secure_delete=ON"); return connection; }
        catch { connection.Dispose(); throw; }
    }

    private void RequireInitialized() { if (!initialized) throw new InvalidOperationException("The My Files catalog is not available."); }
    private string Relative(string path) { CheckPath(path); string relative = Path.GetRelativePath(root, Path.GetFullPath(path)); return relative == "." ? "" : relative; }
    private void CheckPath(string path)
    {
        if (!Contains(path)) throw new InvalidOperationException("The item is outside My Files.");
        _ = ContainedStoragePath.Resolve(root, Path.GetRelativePath(root, Path.GetFullPath(path)));
    }
    private static string Key(string relative) => relative.ToUpperInvariant();
    private static long LastWrite(string path, LibraryItemKind kind) => (kind == LibraryItemKind.File ? File.GetLastWriteTimeUtc(path) : Directory.GetLastWriteTimeUtc(path)).Ticks;

    private static SqliteCommand Command(SqliteConnection connection, string sql, params (string Name, object? Value)[] parameters)
    {
        var command = connection.CreateCommand(); command.CommandText = sql;
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }
    private static void Execute(SqliteConnection connection, string sql, params (string Name, object? Value)[] parameters)
    { using var command = Command(connection, sql, parameters); command.ExecuteNonQuery(); }
    private static long ScalarLong(SqliteConnection connection, string sql, params (string Name, object? Value)[] parameters)
    { using var command = Command(connection, sql, parameters); return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture); }
    private static string? GetState(SqliteConnection connection, string key)
    { using var command = Command(connection, "SELECT value FROM catalog_state WHERE key=$key", ("$key", key)); return command.ExecuteScalar() as string; }
    private static void SetState(SqliteConnection connection, string key, string value) =>
        Execute(connection, "INSERT INTO catalog_state VALUES($key,$value) ON CONFLICT(key) DO UPDATE SET value=excluded.value", ("$key", key), ("$value", value));
}
