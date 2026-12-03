namespace ExcalidrawZ.Storage.Documents;

public static class ContainedStoragePath
{
    public static string Resolve(string root, string relative)
    {
        string parent = Path.GetFullPath(root), path = Path.GetFullPath(Path.Combine(parent, relative));
        string child = Path.GetRelativePath(parent, path);
        if (Path.IsPathRooted(child) || child == ".." || child.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)) throw new InvalidDataException("The item points outside its storage folder.");
        for (string? current = path; current is not null; current = Path.GetDirectoryName(current))
        {
            if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Linked filesystem paths are not supported inside managed storage.");
            if (current.Equals(parent, StringComparison.OrdinalIgnoreCase)) return path;
        }
        throw new InvalidDataException("The storage folder is unavailable.");
    }
}
