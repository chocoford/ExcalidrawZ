using ExcalidrawZ.Domain.Documents;

namespace ExcalidrawZ.Storage.Documents;

public sealed class LibraryWorkspaceService(string libraryRootPath)
{
    private readonly string libraryRoot = Path.GetFullPath(
        string.IsNullOrWhiteSpace(libraryRootPath)
            ? throw new ArgumentException("A library root is required.", nameof(libraryRootPath))
            : libraryRootPath);

    public string CreateGroup(string parentPath, string name)
    {
        string parent = RequireLibraryPath(parentPath);
        string validName = RequireItemName(name);
        Directory.CreateDirectory(parent);
        string destination = Path.Combine(parent, validName);
        if (Directory.Exists(destination) || File.Exists(destination))
        {
            throw new IOException($"A group named '{validName}' already exists.");
        }

        Directory.CreateDirectory(destination);
        return destination;
    }

    public async Task<IReadOnlyList<string>> ImportAsync(
        IEnumerable<string> sourcePaths,
        string destinationGroupPath,
        CancellationToken cancellationToken = default)
    {
        string destinationGroup = RequireLibraryPath(destinationGroupPath);
        Directory.CreateDirectory(destinationGroup);
        List<string> importedPaths = [];

        foreach (string sourcePath in sourcePaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string source = Path.GetFullPath(sourcePath);
            byte[] content = await File.ReadAllBytesAsync(source, cancellationToken);
            _ = ExcalidrawDocument.Parse(System.Text.Encoding.UTF8
                .GetString(content)
                .TrimStart('\uFEFF'));

            string displayName = Path.GetFileNameWithoutExtension(source);
            string destination = FindAvailableFilePath(destinationGroup, displayName);
            await File.WriteAllBytesAsync(destination, content, cancellationToken);
            importedPaths.Add(destination);
        }

        return importedPaths;
    }

    public async Task<IReadOnlyList<string>> ImportFolderAsync(
        string sourceFolderPath,
        string destinationParentPath,
        CancellationToken cancellationToken = default)
    {
        string sourceFolder = Path.GetFullPath(sourceFolderPath);
        if (!Directory.Exists(sourceFolder))
        {
            throw new DirectoryNotFoundException(sourceFolder);
        }
        string destinationParent = RequireLibraryPath(destinationParentPath);
        if (new LibraryWorkspaceService(sourceFolder).IsInLibrary(destinationParent))
        {
            throw new InvalidOperationException("Choose a destination outside the folder being imported.");
        }
        Directory.CreateDirectory(destinationParent);
        string destinationRoot = FindAvailableDirectoryPath(
            destinationParent,
            Path.GetFileName(sourceFolder.TrimEnd(
                Path.DirectorySeparatorChar,
                Path.AltDirectorySeparatorChar)));
        Directory.CreateDirectory(destinationRoot);

        List<string> importedPaths = [];
        foreach (string directory in Directory.EnumerateDirectories(
            sourceFolder,
            "*",
            SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(Path.Combine(
                destinationRoot,
                Path.GetRelativePath(sourceFolder, directory)));
        }
        foreach (string sourceFile in Directory.EnumerateFiles(
            sourceFolder,
            "*.excalidraw",
            SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            byte[] content = await File.ReadAllBytesAsync(sourceFile, cancellationToken);
            _ = ExcalidrawDocument.Parse(System.Text.Encoding.UTF8
                .GetString(content)
                .TrimStart('\uFEFF'));
            string destination = Path.Combine(
                destinationRoot,
                Path.GetRelativePath(sourceFolder, sourceFile));
            await File.WriteAllBytesAsync(destination, content, cancellationToken);
            importedPaths.Add(destination);
        }
        return importedPaths;
    }

    public string RenameFile(string path, string name)
    {
        string source = RequireLibraryPath(path);
        string destination = Path.Combine(
            Path.GetDirectoryName(source) ?? libraryRoot,
            $"{RequireItemName(name)}.excalidraw");
        if (!string.Equals(source, destination, StringComparison.OrdinalIgnoreCase) &&
            File.Exists(destination))
        {
            throw new IOException($"A file named '{Path.GetFileName(destination)}' already exists.");
        }

        File.Move(source, destination);
        return destination;
    }

    public string RenameGroup(string path, string name)
    {
        string source = RequireLibraryPath(path);
        if (string.Equals(source, libraryRoot, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The library root cannot be renamed.");
        }

        string destination = Path.Combine(
            Path.GetDirectoryName(source) ?? libraryRoot,
            RequireItemName(name));
        if (!string.Equals(source, destination, StringComparison.OrdinalIgnoreCase) &&
            Directory.Exists(destination))
        {
            throw new IOException($"A group named '{Path.GetFileName(destination)}' already exists.");
        }

        Directory.Move(source, destination);
        return destination;
    }

    public string DuplicateFile(string path)
    {
        string source = RequireLibraryPath(path);
        string destination = FindAvailableFilePath(
            Path.GetDirectoryName(source) ?? libraryRoot,
            Path.GetFileNameWithoutExtension(source));
        File.Copy(source, destination);
        return destination;
    }

    public bool IsInLibrary(string path)
    {
        string candidate = Path.GetFullPath(path);
        string relative = Path.GetRelativePath(libraryRoot, candidate);
        return relative == "." ||
            (!Path.IsPathRooted(relative) &&
             relative != ".." &&
             !relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal) &&
             !relative.StartsWith($"..{Path.AltDirectorySeparatorChar}", StringComparison.Ordinal));
    }

    private string RequireLibraryPath(string path)
    {
        string fullPath = Path.GetFullPath(path);
        return IsInLibrary(fullPath)
            ? fullPath
            : throw new InvalidOperationException("The item is outside the ExcalidrawZ library.");
    }

    private static string RequireItemName(string name)
    {
        string value = name.Trim();
        if (string.IsNullOrWhiteSpace(value) ||
            value is "." or ".." ||
            value.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new ArgumentException("Enter a valid name.", nameof(name));
        }

        return value;
    }

    private static string FindAvailableFilePath(string directoryPath, string displayName)
    {
        for (int suffix = 0; ; suffix++)
        {
            string candidateName = suffix == 0 ? displayName : $"{displayName}-{suffix}";
            string candidate = Path.Combine(directoryPath, $"{candidateName}.excalidraw");
            if (!File.Exists(candidate))
            {
                return candidate;
            }
        }
    }

    private static string FindAvailableDirectoryPath(string parentPath, string displayName)
    {
        for (int suffix = 0; ; suffix++)
        {
            string candidateName = suffix == 0 ? displayName : $"{displayName}-{suffix}";
            string candidate = Path.Combine(parentPath, candidateName);
            if (!Directory.Exists(candidate) && !File.Exists(candidate))
            {
                return candidate;
            }
        }
    }
}
