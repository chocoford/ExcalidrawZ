using System.Text;
using ExcalidrawZ.Domain.Documents;

namespace ExcalidrawZ.Storage.Documents;

public sealed record ArchiveExportProgress(int Completed, int Total);
public sealed record ArchiveExportResult(string FolderPath, int Exported, IReadOnlyList<string> FailedFiles, int SkippedLocked = 0);
public sealed record ArchiveExportOptions(bool IncludeLockedFiles = false, string? RecoveryKey = null, Func<string, string>? DisplayName = null);

public static class LibraryArchiveExporter
{
    public static async Task<ArchiveExportResult> ExportAsync(string libraryPath, string destinationParent,
        IProgress<ArchiveExportProgress>? progress = null, CancellationToken cancellationToken = default) =>
        await ExportAsync(libraryPath, destinationParent, new ArchiveExportOptions(), progress, cancellationToken).ConfigureAwait(false);

    public static async Task<ArchiveExportResult> ExportAsync(string libraryPath, string destinationParent,
        ArchiveExportOptions options, IProgress<ArchiveExportProgress>? progress = null, CancellationToken cancellationToken = default)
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
        options ??= new();
        if (options.IncludeLockedFiles) _ = LockedContentEnvelope.ParseRecoveryKey(options.RecoveryKey ?? throw new InvalidOperationException("Unlock locked drawings before including them in the archive."));
        string folder = Path.Combine(parent, $"ExcalidrawZ Archive {DateTime.Now:yyyy-MM-dd HH-mm-ss}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        AtomicFileDocumentStore store = new();
        List<string> failed = [];
        int exported = 0, skippedLocked = 0;
        string ExportPath(string path, bool file)
        {
            string[] parts = Path.GetRelativePath(root, path).Split(Path.DirectorySeparatorChar);
            string source = root, target = folder;
            for (int index = 0; index < parts.Length; index++)
            {
                source = Path.Combine(source, parts[index]);
                string name = options.DisplayName?.Invoke(source) ?? (file && index == parts.Length - 1 ? Path.GetFileNameWithoutExtension(source) : parts[index]);
                name = LibraryGroupDisplayNames.Validate(name);
                if (file && index == parts.Length - 1 && !name.EndsWith(".excalidraw", StringComparison.OrdinalIgnoreCase)) name += ".excalidraw";
                target = Path.Combine(target, name);
            }
            return target;
        }
        foreach (string directory in Directory.EnumerateDirectories(root, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System }))
            Directory.CreateDirectory(ExportPath(directory, false));
        progress?.Report(new(0, files.Length));
        for (int index = 0; index < files.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string file = files[index];
            try
            {
                byte[] bytes = await File.ReadAllBytesAsync(file, cancellationToken);
                if (LockedContentEnvelope.IsLocked(bytes))
                {
                    if (!options.IncludeLockedFiles) { skippedLocked++; continue; }
                    var identity = LockedContentEnvelope.Inspect(bytes);
                    bytes = LockedContentEnvelope.Decrypt(bytes, options.RecoveryKey!, identity.ContentType, identity.ContentId);
                }
                _ = ExcalidrawDocument.Parse(Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF'));
                string destination = ExportPath(file, true);
                if (File.Exists(destination)) throw new IOException("Two library entries have the same archive name.");
                await store.WriteAsync(destination, bytes, cancellationToken);
                exported++;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or System.Security.Cryptography.CryptographicException or ArgumentException)
            {
                failed.Add(Path.GetRelativePath(root, file));
            }
            finally { progress?.Report(new(index + 1, files.Length)); }
        }
        return new(folder, exported, failed, skippedLocked);
    }
}
