using ExcalidrawZ.Domain.Documents;
using Microsoft.Data.Sqlite;

namespace ExcalidrawZ.Storage.Documents;

public sealed partial class LibraryCatalog
{
    /// <summary>Journal the filesystem operation before moving bytes, then publish the new relationships atomically.</summary>
    public void Move(string sourcePath, string destinationPath)
    {
        using var mutation = EnterMutation();
        lock (sync)
        {
            RequireInitialized();
            string source = Path.GetFullPath(sourcePath), destination = Path.GetFullPath(destinationPath);
            CheckPath(source); CheckPath(destination);
            LibraryItem item = Find(source) ?? throw new FileNotFoundException("The library item was not found.", source);
            if (item.Role is not null) throw new InvalidOperationException("This library group has a fixed storage location.");
            if (source == destination) return;
            bool caseOnly = source.Equals(destination, StringComparison.OrdinalIgnoreCase);
            if (!caseOnly && item.Kind == LibraryItemKind.Group && IsUnder(destination, source))
                throw new IOException("A group cannot be moved inside itself.");
            if (!caseOnly && (File.Exists(destination) || Directory.Exists(destination) || Find(destination) is { State: LibraryItemState.Active }))
                throw new IOException("The destination already exists.");
            if (!Directory.Exists(Path.GetDirectoryName(destination))) throw new DirectoryNotFoundException(Path.GetDirectoryName(destination));
            string? staging = caseOnly ? Path.Combine(Path.GetDirectoryName(source)!, ".library-move-" + Guid.NewGuid().ToString("N")) : null;
            string operation = Guid.NewGuid().ToString();
            using var connection = Open();
            Execute(connection, "INSERT INTO pending_moves VALUES($id,$item,$source,$destination,$staging)",
                ("$id", operation), ("$item", item.Id.ToString()), ("$source", source), ("$destination", destination), ("$staging", staging));
            bool bytesMoved = false;
            try
            {
                MoveBytes(item.Kind, source, staging ?? destination);
                bytesMoved = true;
                if (staging is not null) MoveBytes(item.Kind, staging, destination);
                using var transaction = connection.BeginTransaction();
                Relocate(connection, item.Id, source, destination);
                Execute(connection, "DELETE FROM pending_moves WHERE id=$id", ("$id", operation));
                transaction.Commit(); Reload(connection);
            }
            catch
            {
                // Keep the journal when bytes have moved; startup can finish publishing the new path.
                if (!bytesMoved)
                    Execute(connection, "DELETE FROM pending_moves WHERE id=$id", ("$id", operation));
                throw;
            }
        }
    }

    /// <summary>Called after a successful deletion or a move out of My Files. Reusing the path gets a new identity.</summary>
    public void Forget(string path)
    {
        lock (sync)
        {
            RequireInitialized(); CheckPath(path);
            using var connection = Open(); using var transaction = connection.BeginTransaction();
            foreach (LibraryItem item in items.Values.Where(item => item.Role is null && item.State != LibraryItemState.Deleted && IsUnder(item.Path, path)))
                Execute(connection, "UPDATE library_items SET state=2,path_key=NULL WHERE id=$id", ("$id", item.Id.ToString()));
            transaction.Commit(); Reload(connection);
        }
    }

    private void RecoverMoves(SqliteConnection connection)
    {
        List<(string Id, Guid Item, string Source, string Destination, string? Staging)> pending = [];
        using (var command = Command(connection, "SELECT id,item_id,source,destination,staging FROM pending_moves"))
        using (var reader = command.ExecuteReader())
            while (reader.Read()) pending.Add((reader.GetString(0), Guid.Parse(reader.GetString(1)), reader.GetString(2), reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetString(4)));
        foreach (var move in pending)
        {
            CheckPath(move.Source); CheckPath(move.Destination);
            LibraryItem item = ReadItems(connection).Single(item => item.Id == move.Item);
            if (move.Staging is not null)
            {
                CheckPath(move.Staging);
                if (Exists(item.Kind, move.Staging))
                {
                    if (Exists(item.Kind, move.Destination)) throw new IOException("An interrupted My Files move has conflicting destinations. Its files were preserved.");
                    MoveBytes(item.Kind, move.Staging, move.Destination);
                }
            }
            bool caseOnly = move.Source.Equals(move.Destination, StringComparison.OrdinalIgnoreCase);
            bool compareSpelling = caseOnly && Path.GetFileName(move.Source) != Path.GetFileName(move.Destination);
            bool isFolder = item.Kind == LibraryItemKind.Group;
            bool sourceExists = compareSpelling ? ContainedStoragePath.ExistsWithExactName(move.Source, isFolder) : Exists(item.Kind, move.Source);
            bool destinationExists = compareSpelling ? ContainedStoragePath.ExistsWithExactName(move.Destination, isFolder) : Exists(item.Kind, move.Destination);
            if (destinationExists && (!sourceExists || caseOnly && !compareSpelling)) Relocate(connection, item.Id, move.Source, move.Destination);
            else if (!sourceExists || destinationExists) throw new IOException("An interrupted My Files move could not be resolved. Its files were preserved.");
            Execute(connection, "DELETE FROM pending_moves WHERE id=$id", ("$id", move.Id));
        }
    }

    private void Relocate(SqliteConnection connection, Guid id, string source, string destination)
    {
        var moved = ReadItems(connection).Where(item => item.State != LibraryItemState.Deleted && IsUnder(item.Path, source)).ToArray();
        Guid parent = EnsureItem(connection, Path.GetDirectoryName(destination)!, LibraryItemKind.Group);
        // Release unique keys before assigning them, including case-only changes and missing destinations.
        foreach (LibraryItem item in moved) Execute(connection, "UPDATE library_items SET path_key=NULL WHERE id=$id", ("$id", item.Id.ToString()));
        foreach (LibraryItem item in moved)
        {
            string newPath = item.Id == id ? destination : Path.Combine(destination, Path.GetRelativePath(source, item.Path));
            string relative = Relative(newPath);
            Execute(connection, "UPDATE library_items SET state=2,path_key=NULL WHERE path_key=$key AND state=1", ("$key", Key(relative)));
            Execute(connection, "UPDATE library_items SET relative_path=$path,path_key=$key,parent_id=$parent,name=$name,updated_at=$time WHERE id=$id",
                ("$path", relative), ("$key", Key(relative)), ("$parent", (item.Id == id ? parent : item.ParentId)?.ToString()),
                ("$name", item.Id == id ? item.Kind == LibraryItemKind.File ? Path.GetFileNameWithoutExtension(destination) : Path.GetFileName(destination) : item.Name),
                ("$time", LastWrite(newPath, item.Kind)), ("$id", item.Id.ToString()));
        }
    }

    private static bool IsUnder(string path, string parent)
    {
        string relative = Path.GetRelativePath(Path.GetFullPath(parent), Path.GetFullPath(path));
        return relative == "." || !Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }
    private static bool Exists(LibraryItemKind kind, string path) => kind == LibraryItemKind.File ? File.Exists(path) : Directory.Exists(path);

    private static void MoveBytes(LibraryItemKind kind, string source, string destination)
    { if (kind == LibraryItemKind.File) File.Move(source, destination); else Directory.Move(source, destination); }
}
