namespace ExcalidrawZ.Domain.Documents;

/// <summary>Session-owned external documents, edited in place and never implicitly imported or deleted.</summary>
public sealed class TemporaryDocumentWorkspace
{
    private readonly List<string> paths = [];
    public IReadOnlyList<string> Paths => paths.AsReadOnly();
    public bool Contains(string path) => paths.Contains(Path.GetFullPath(path), StringComparer.OrdinalIgnoreCase);
    public bool Register(string path)
    {
        string fullPath = Path.GetFullPath(path);
        if (Contains(fullPath)) return false;
        paths.Add(fullPath); return true;
    }
    public bool Close(string path)
    {
        string fullPath = Path.GetFullPath(path);
        return paths.RemoveAll(candidate => candidate.Equals(fullPath, StringComparison.OrdinalIgnoreCase)) > 0;
    }
    public void Relocate(string source, string destination)
    {
        int index = paths.FindIndex(path => path.Equals(Path.GetFullPath(source), StringComparison.OrdinalIgnoreCase));
        if (index < 0) return;
        string fullPath = Path.GetFullPath(destination);
        if (Contains(fullPath) && !source.Equals(destination, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The external drawing is already open.");
        paths[index] = fullPath;
    }
}
