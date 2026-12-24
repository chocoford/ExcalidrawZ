namespace ExcalidrawZ.Storage.Documents;

public sealed record DrawingBrowserEntry(string Name, string Path, bool IsDirectory, DateTime ModifiedAt, bool IsCloudPlaceholder = false);

/// <summary>Reads one folder at a time without changing the application's active library location.</summary>
public static class DrawingFileBrowser
{
    public static Task<IReadOnlyList<DrawingBrowserEntry>> ReadFolderAsync(
        string path, CancellationToken cancellationToken = default) => Task.Run<IReadOnlyList<DrawingBrowserEntry>>(() =>
    {
        EnumerationOptions options = new()
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = false,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint,
        };
        List<DrawingBrowserEntry> entries = [];
        foreach (FileSystemInfo entry in new DirectoryInfo(path).EnumerateFileSystemInfos("*", options))
        {
            cancellationToken.ThrowIfCancellationRequested();
            bool isDirectory = entry is DirectoryInfo;
            if (!isDirectory && !entry.Extension.Equals(".excalidraw", StringComparison.OrdinalIgnoreCase) &&
                !entry.Extension.Equals(".json", StringComparison.OrdinalIgnoreCase)) continue;
            entries.Add(new DrawingBrowserEntry(
                isDirectory ? entry.Name : System.IO.Path.GetFileNameWithoutExtension(entry.Name),
                entry.FullName, isDirectory, entry.LastWriteTimeUtc));
        }
        return entries.OrderBy(entry => !entry.IsDirectory)
            .ThenByDescending(entry => entry.IsDirectory ? DateTime.MinValue : entry.ModifiedAt)
            .ThenBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }, cancellationToken);
}
