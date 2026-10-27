using System.Text;
using ExcalidrawZ.Domain.Documents;

namespace ExcalidrawZ.Storage.Documents;

public sealed record ArchiveExportProgress(int Completed, int Total);
public sealed record ArchiveExportResult(string FolderPath, int Exported, IReadOnlyList<string> FailedFiles);

public static class LibraryArchiveExporter
{
    public static async Task<ArchiveExportResult> ExportAsync(string libraryPath, string destinationParent,
        IProgress<ArchiveExportProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        string root = Path.GetFullPath(libraryPath);
        string parent = Path.GetFullPath(destinationParent);
        string relative = Path.GetRelativePath(root, parent);
        if (relative == "." || (!Path.IsPathRooted(relative) && relative != ".." &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)))
            throw new InvalidOperationException("Choose an archive destination outside the local library.");

        string[] files = Directory.EnumerateFiles(root, "*.excalidraw", new EnumerationOptions
        {
            RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System,
            IgnoreInaccessible = false,
        }).ToArray();
        cancellationToken.ThrowIfCancellationRequested();
        string folder = Path.Combine(parent, $"ExcalidrawZ Archive {DateTime.Now:yyyy-MM-dd HH-mm-ss}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        AtomicFileDocumentStore store = new();
        List<string> failed = [];
        int exported = 0;
        progress?.Report(new(0, files.Length));
        for (int index = 0; index < files.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string file = files[index];
            try
            {
                byte[] bytes = await File.ReadAllBytesAsync(file, cancellationToken);
                _ = ExcalidrawDocument.Parse(Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF'));
                string destination = Path.Combine(folder, Path.GetRelativePath(root, file));
                await store.WriteAsync(destination, bytes, cancellationToken);
                exported++;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                failed.Add(Path.GetRelativePath(root, file));
            }
            progress?.Report(new(index + 1, files.Length));
        }
        return new(folder, exported, failed);
    }
}
