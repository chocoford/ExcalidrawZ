using ExcalidrawZ.Domain.Documents;

namespace ExcalidrawZ.Storage.Documents;

public sealed class LibraryWorkspaceService(string libraryRootPath, LibraryCatalog? catalog = null)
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
        catalog?.RegisterGroup(destination);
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
            byte[] content = (await DocumentFileAccess.ReadAsync(source, cancellationToken)).Content;
            string extension = Path.GetExtension(source);
            if (extension.Equals(".excalidraw", StringComparison.OrdinalIgnoreCase) && LockedContentEnvelope.IsLocked(content))
            {
                if (content.Length > DrawingSceneImporter.MaximumBytes)
                    throw new InvalidDataException("Choose a drawing no larger than 64 MB.");
                if (LockedContentEnvelope.Inspect(content).ContentType != "file")
                    throw new InvalidDataException("The encrypted content is not a drawing.");
            }
            else
            {
                ExcalidrawDocument scene = DrawingSceneImporter.Read(content, extension);
                if (DrawingSceneImporter.IsSceneImage(source))
                    content = System.Text.Encoding.UTF8.GetBytes(scene.ToJson(writeIndented: true));
            }

            string displayName = DrawingSceneImporter.DisplayName(source);
            string destination = await CreateUniqueDrawingAsync(destinationGroup, displayName,
                path => AtomicFileDocumentStore.CreateNewAsync(path, content, cancellationToken), cancellationToken);
            catalog?.RegisterFile(destination);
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
        catalog?.RegisterGroup(destinationRoot);

        List<string> importedPaths = [];
        foreach (string directory in Directory.EnumerateDirectories(
            sourceFolder,
            "*",
            SearchOption.AllDirectories))
        {
            string created = Path.Combine(
                destinationRoot,
                Path.GetRelativePath(sourceFolder, directory));
            Directory.CreateDirectory(created);
            catalog?.RegisterGroup(created);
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
            await AtomicFileDocumentStore.CreateNewAsync(destination, content, cancellationToken);
            catalog?.RegisterFile(destination);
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

        MoveFile(source, destination);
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

        if (catalog is not null) catalog.Move(source, destination);
        else Directory.Move(source, destination);
        return destination;
    }

    public string DuplicateFile(string path)
    {
        string source = RequireLibraryPath(path);
        string destination = FindAvailableFilePath(
            Path.GetDirectoryName(source) ?? libraryRoot,
            Path.GetFileNameWithoutExtension(source));
        File.Copy(source, destination);
        catalog?.RegisterFile(destination);
        return destination;
    }

    public void MoveFile(string source, string destination)
    {
        RequireLibraryPath(source); RequireLibraryPath(destination);
        if (catalog is not null) catalog.Move(source, destination);
        else File.Move(source, destination);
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
        if (catalog is { IsInitialized: false }) throw new InvalidOperationException("The My Files catalog is not available.");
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
            string candidate = DrawingPath(directoryPath, displayName, suffix);
            if (!File.Exists(candidate) && !Directory.Exists(candidate))
            {
                return candidate;
            }
        }
    }

    internal static Task<string> CreateUniqueDrawingAsync(string directory, string displayName,
        Func<string, Task> create, CancellationToken token) =>
        AtomicFileDocumentStore.CreateAtAvailablePathAsync(suffix => DrawingPath(directory, displayName, suffix), create, token);

    private static string DrawingPath(string directory, string name, int suffix) =>
        Path.Combine(directory, suffix == 0 ? $"{name}.excalidraw" : $"{name}-{suffix}.excalidraw");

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
