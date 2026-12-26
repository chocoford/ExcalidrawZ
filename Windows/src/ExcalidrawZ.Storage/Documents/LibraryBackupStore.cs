using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using ExcalidrawZ.Domain.Documents;

namespace ExcalidrawZ.Storage.Documents;

public sealed record LibraryBackupFile(string RelativePath, long Length, string Sha256, JsonElement? Presentation = null,
    string? SourceId = null, string? SourceName = null, string? SourceRelativePath = null, Guid? LibraryItemId = null)
{
    public string DisplayPath => SourceName is null ? RelativePath : SourceName + " / " + SourceRelativePath;
}
public sealed record LibraryBackupSource(string Name, string Path)
{
    public string Id => Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(System.IO.Path.GetFullPath(Path).ToUpperInvariant())))[..16];
}
public sealed record LibraryBackupRecord(string Id, DateTimeOffset CreatedAt, IReadOnlyList<LibraryBackupFile> Files);
public sealed record EncryptedBackupDrawing(string Path, string Version);

/// <summary>Complete, immutable backups. Publish the manifest last, restore only verified files.</summary>
public sealed class LibraryBackupStore(string root, string backups, IAtomicDocumentStore writer,
    Func<string, Task<JsonElement?>>? capturePresentation = null, Func<string, JsonElement, Task>? restorePresentation = null,
    LibraryCatalog? catalog = null, IReadOnlyList<LibraryBackupSource>? linkedSources = null) : IDisposable
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> ProtectionGates = new(StringComparer.OrdinalIgnoreCase);
    public static SemaphoreSlim ProtectionGate(string libraryRoot) => ProtectionGates.GetOrAdd(Path.GetFullPath(libraryRoot), _ => new(1, 1));
    private readonly SemaphoreSlim gate = new(1, 1);
    public string BackupsPath => Path.GetFullPath(backups);
    public void Dispose() => gate.Dispose();

    public async Task<IReadOnlyList<LibraryBackupRecord>> ListAsync(CancellationToken token = default)
    {
        List<LibraryBackupRecord> result = [];
        if (!Directory.Exists(backups)) return result;
        foreach (string directory in Directory.EnumerateDirectories(backups, "*", new EnumerationOptions
            { AttributesToSkip = FileAttributes.ReparsePoint }))
        {
            token.ThrowIfCancellationRequested();
            string id = Path.GetFileName(directory);
            if (!IsId(id)) continue;
            try
            {
                result.Add(await ReadPublishedBackupAsync(id, token));
            }
            catch (Exception exception) when (exception is IOException or JsonException or InvalidDataException) { }
        }
        return result.OrderByDescending(item => item.CreatedAt).ToArray();
    }

    public async Task<LibraryBackupRecord> CreateAsync(CancellationToken token = default)
    {
        await gate.WaitAsync(token);
        var protection = ProtectionGate(root);
        try
        {
            await protection.WaitAsync(token);
            try
            {
                EnsureBackupOutsideSource(root);
                foreach (var source in linkedSources ?? []) EnsureBackupOutsideSource(source.Path);
                Directory.CreateDirectory(root);
                string destination = ContainedPath(backups, Guid.NewGuid().ToString("N"));
                LibraryBackupRecord record;
                try { record = await WriteBackupAsync(destination, token); }
                catch
                {
                    TryRemoveUnpublishedBackup(destination);
                    throw;
                }
                await PruneAsync(record.CreatedAt.LocalDateTime.Date, token);
                return record;
            }
            finally { protection.Release(); }
        }
        finally { gate.Release(); }
    }

    private async Task<LibraryBackupRecord> WriteBackupAsync(string destination, CancellationToken token)
    {
        List<LibraryBackupFile> files = [];
        foreach (string path in Directory.EnumerateFiles(root, "*.excalidraw", new EnumerationOptions { RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint, MatchCasing = MatchCasing.CaseInsensitive }))
        {
            string relative = Path.GetRelativePath(root, path);
            Guid? itemId = ManagedItemId(path);
            byte[] bytes = await File.ReadAllBytesAsync(path, token);
            JsonElement? presentation = capturePresentation is null ? null : await capturePresentation(path);
            if (itemId != ManagedItemId(path)) throw new IOException("The drawing moved while it was being backed up. Try the backup again.");
            await writer.WriteAsync(ContainedPath(destination, relative), bytes, token);
            files.Add(new(relative, bytes.LongLength, Convert.ToHexStringLower(SHA256.HashData(bytes)),
                presentation, LibraryItemId: itemId));
        }
        foreach (LibraryBackupSource source in (linkedSources ?? []).DistinctBy(source => source.Id))
        {
            string sourceRoot = Path.GetFullPath(source.Path);
            if (!Directory.Exists(sourceRoot)) throw new DirectoryNotFoundException($"The linked backup folder '{source.Name}' is unavailable.");
            string prefix = Path.Combine("_ExcalidrawZ_Linked", LibraryGroupDisplayNames.Validate(source.Name) + "-" + source.Id);
            foreach (string path in Directory.EnumerateFiles(sourceRoot, "*", new EnumerationOptions { RecurseSubdirectories = true,
                AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System | FileAttributes.Offline }))
            {
                string sourceRelative = Path.GetRelativePath(sourceRoot, path);
                _ = ContainedPath(sourceRoot, sourceRelative);
                string relative = Path.Combine(prefix, sourceRelative);
                if (files.Any(file => file.RelativePath.Equals(relative, StringComparison.OrdinalIgnoreCase))) throw new IOException("The backup contains conflicting file paths.");
                string output = ContainedPath(destination, relative);
                var (length, hash) = await CopyLinkedSnapshotAsync(path, output, token);
                JsonElement? presentation = Path.GetExtension(path).Equals(".excalidraw", StringComparison.OrdinalIgnoreCase) && capturePresentation is not null ? await capturePresentation(path) : null;
                files.Add(new(relative, length, hash, presentation, source.Id, source.Name, sourceRelative));
            }
        }
        LibraryBackupRecord record = new(Path.GetFileName(destination), DateTimeOffset.UtcNow, files);
        await writer.WriteAsync(Path.Combine(destination, "manifest.json"), JsonSerializer.SerializeToUtf8Bytes(record), token);
        return record;
    }

    private async Task<(long Length, string Sha256)> CopyLinkedSnapshotAsync(string source, string destination, CancellationToken token)
    {
        if (writer is AtomicFileDocumentStore)
            return await AtomicFileDocumentStore.CopySnapshotAsync(source, destination, token).ConfigureAwait(false);
        byte[] bytes = await File.ReadAllBytesAsync(source, token).ConfigureAwait(false);
        await writer.WriteAsync(destination, bytes, token).ConfigureAwait(false);
        return (bytes.LongLength, Convert.ToHexStringLower(SHA256.HashData(bytes)));
    }

    private static void TryRemoveUnpublishedBackup(string destination)
    {
        if (File.Exists(Path.Combine(destination, "manifest.json"))) return;
        try { Directory.Delete(destination, recursive: true); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
    }

    public async Task<byte[]> ReadFileAsync(LibraryBackupRecord record, string relativePath, CancellationToken token = default)
    {
        var stored = await ReadPublishedBackupAsync(record.Id, token);
        return await ReadVerifiedBackupFileAsync(stored.Id, FindBackupFile(stored, relativePath), token);
    }

    private async Task<LibraryBackupRecord> ReadPublishedBackupAsync(string id, CancellationToken token)
    {
        if (!IsId(id)) throw new InvalidDataException("Invalid backup identifier.");
        string manifest = ContainedPath(backups, Path.Combine(id, "manifest.json"));
        string json;
        try { json = await File.ReadAllTextAsync(manifest, token); }
        catch (IOException error) when (error is FileNotFoundException or DirectoryNotFoundException)
        { throw new IOException("The backup no longer exists.", error); }
        if (JsonSerializer.Deserialize<LibraryBackupRecord>(json) is not { Files: not null } stored || stored.Id != id ||
            stored.Files.Any(file => file is null))
            throw new InvalidDataException("The backup manifest is damaged.");
        return stored;
    }

    private static LibraryBackupFile FindBackupFile(LibraryBackupRecord record, string relativePath) =>
        record.Files.SingleOrDefault(file => file.RelativePath == relativePath)
        ?? throw new IOException("The drawing is not part of this backup.");

    private async Task<byte[]> ReadVerifiedBackupFileAsync(string id, LibraryBackupFile entry, CancellationToken token)
    {
        byte[] bytes = await File.ReadAllBytesAsync(ContainedPath(Path.Combine(backups, id), entry.RelativePath), token);
        if (bytes.LongLength != entry.Length || Convert.ToHexStringLower(SHA256.HashData(bytes)) != entry.Sha256)
            throw new InvalidDataException("The backup drawing is incomplete or damaged.");
        return bytes;
    }

    public async Task<string> RestoreCopyAsync(LibraryBackupRecord record, string relativePath, CancellationToken token = default)
    {
        var stored = await ReadPublishedBackupAsync(record.Id, token);
        LibraryBackupFile entry = FindBackupFile(stored, relativePath);
        byte[] bytes = await ReadVerifiedBackupFileAsync(stored.Id, entry, token);
        LibraryBackupSource? source = (linkedSources ?? []).FirstOrDefault(source => source.Id == entry.SourceId && Directory.Exists(source.Path));
        string original = entry.SourceId is null ? ContainedPath(root, relativePath) : source is not null
            ? ContainedPath(source.Path, entry.SourceRelativePath ?? throw new InvalidDataException("The backup's source path is missing."))
            : ContainedPath(root, Path.Combine("Restored " + LibraryGroupDisplayNames.Validate(entry.SourceName ?? "local folder"), entry.SourceRelativePath ?? throw new InvalidDataException("The backup's source path is missing.")));
        string directory = Path.GetDirectoryName(original)!;
        string stem = Path.GetFileNameWithoutExtension(original) + " (restored)";
        string extension = Path.GetExtension(original);
        string destination = await AtomicFileDocumentStore.CreateAtAvailablePathAsync(
            suffix => Path.Combine(directory, suffix == 0 ? stem + extension : $"{stem} {suffix + 1}{extension}"),
            path => writer is AtomicFileDocumentStore
                ? AtomicFileDocumentStore.CreateNewAsync(path, bytes, token)
                : writer.WriteAsync(path, bytes, token), token);
        if (catalog?.Contains(destination) == true && extension.Equals(".excalidraw", StringComparison.OrdinalIgnoreCase)) catalog.RegisterFile(destination);
        if (restorePresentation is not null && entry.Presentation is { } presentation)
            await restorePresentation(destination, presentation);
        return destination;
    }

    public static IReadOnlySet<string> RetainedIds(IEnumerable<LibraryBackupRecord> records, DateTime today)
    {
        HashSet<string> retained = [], months = [], years = [];
        foreach (var record in records.OrderByDescending(record => record.CreatedAt))
        {
            DateTime date = record.CreatedAt.LocalDateTime.Date;
            int days = (today.Date - date).Days;
            if (days <= 7 || days <= 365 && months.Add(date.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture)) ||
                days > 365 && years.Add(date.ToString("yyyy", System.Globalization.CultureInfo.InvariantCulture))) retained.Add(record.Id);
        }
        return retained;
    }

    private void EnsureBackupOutsideSource(string source)
    {
        string relative = Path.GetRelativePath(Path.GetFullPath(source), BackupsPath);
        if (relative == "." || !Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new InvalidOperationException("Keep backups outside every folder being backed up.");
    }

    private async Task PruneAsync(DateTime today, CancellationToken token)
    {
        var records = await ListAsync(token);
        var keep = RetainedIds(records, today);
        foreach (var record in records) { token.ThrowIfCancellationRequested(); if (!keep.Contains(record.Id)) Delete(record); }
    }

    public async Task ExportAsync(LibraryBackupRecord record, string destination, CancellationToken token = default)
    {
        var stored = await ReadPublishedBackupAsync(record.Id, token);
        using MemoryStream bytes = new();
        using (ZipArchive zip = new(bytes, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var file in stored.Files)
            {
                byte[] content = await ReadVerifiedBackupFileAsync(stored.Id, file, token);
                using (Stream stream = zip.CreateEntry(file.RelativePath.Replace('\\', '/')).Open()) await stream.WriteAsync(content, token);
                if (file.Presentation is { } metadata)
                {
                    using Stream stream = zip.CreateEntry("_ExcalidrawZ/presentation/" + file.RelativePath.Replace('\\', '/') + ".json").Open();
                    await stream.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(metadata), token);
                }
            }
        await writer.WriteAsync(destination, bytes.ToArray(), token);
    }

    public async Task ProtectDrawingAsync(string drawingPath, string recoveryKey, string contentId, CancellationToken token = default)
    {
        string relative = Path.GetRelativePath(root, drawingPath);
        Guid? itemId = ManagedItemId(drawingPath);
        foreach (var old in await ListAsync(token))
        {
            var matches = old.Files.Where(file => file.SourceId is null &&
                (file.LibraryItemId is { } backupItem && itemId is { } currentItem ? backupItem == currentItem :
                    file.RelativePath.Equals(relative, StringComparison.OrdinalIgnoreCase))).ToArray();
            if (matches.Length == 0) continue;
            Dictionary<string, byte[]> protectedFiles = new(StringComparer.Ordinal);
            foreach (var match in matches)
            {
                byte[] bytes = await ReadVerifiedBackupFileAsync(old.Id, match, token);
                if (!LockedContentEnvelope.IsLocked(bytes))
                    protectedFiles.Add(match.RelativePath, LockedContentEnvelope.Encrypt(bytes, recoveryKey, "file", contentId));
            }
            if (protectedFiles.Count == 0) continue;
            string id = Guid.NewGuid().ToString("N"); List<LibraryBackupFile> files = [];
            foreach (var file in old.Files)
            {
                bool protectedDrawing = protectedFiles.TryGetValue(file.RelativePath, out byte[]? encrypted);
                byte[] bytes = encrypted ?? await ReadVerifiedBackupFileAsync(old.Id, file, token);
                await writer.WriteAsync(ContainedPath(Path.Combine(backups, id), file.RelativePath), bytes, token);
                JsonElement? metadata = file.Presentation;
                if (protectedDrawing && metadata is { } value)
                {
                    byte[] clear = System.Text.Encoding.UTF8.GetBytes(value.GetRawText());
                    if (!LockedContentEnvelope.IsLocked(clear)) metadata = JsonSerializer.Deserialize<JsonElement>(LockedContentEnvelope.Encrypt(clear, recoveryKey, "presentation", contentId));
                }
                files.Add(file with { Length = bytes.LongLength, Sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)),
                    Presentation = metadata, LibraryItemId = protectedDrawing ? itemId ?? file.LibraryItemId : file.LibraryItemId });
            }
            var replacement = new LibraryBackupRecord(id, old.CreatedAt, files);
            await writer.WriteAsync(Path.Combine(backups, id, "manifest.json"), JsonSerializer.SerializeToUtf8Bytes(replacement), token);
            Delete(old);
        }
    }

    private Guid? ManagedItemId(string path) => catalog?.IsInitialized == true ? catalog.Find(path)?.Id : null;

    public void Delete(LibraryBackupRecord record)
    {
        if (!IsId(record.Id)) throw new InvalidDataException("Invalid backup identifier.");
        string path = ContainedPath(backups, record.Id);
        if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
    }

    public async Task<IReadOnlyList<EncryptedBackupDrawing>> EncryptedDrawingsAsync(CancellationToken token = default)
    {
        if (!Directory.Exists(backups)) return [];
        // Preserve plaintext files and their snapshot metadata. Inspect bytes rather
        // than trusting old manifests; interrupted cleanup can leave orphan files.
        List<EncryptedBackupDrawing> result = [];
        foreach (string path in Directory.EnumerateFiles(backups, "*.excalidraw", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
        {
            string safe = ContainedPath(backups, Path.GetRelativePath(backups, path));
            byte[] bytes = await File.ReadAllBytesAsync(safe, token).ConfigureAwait(false);
            if (LockedContentEnvelope.IsLocked(bytes)) result.Add(new(safe, DocumentFileAccess.ComputeVersion(bytes)));
        }
        return result;
    }

    public async Task<int> DeleteEncryptedDrawingsAsync(IReadOnlyList<EncryptedBackupDrawing> reviewed, CancellationToken token = default)
    {
        var current = await EncryptedDrawingsAsync(token).ConfigureAwait(false);
        if (!SameEncryptedDrawings(reviewed, current)) throw new IOException("The encrypted backups changed. Review the affected content and confirm again.");
        var removed = current.Select(file => file.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var record in await ListAsync(token).ConfigureAwait(false))
        {
            var kept = record.Files.Where(file => !removed.Contains(ContainedPath(Path.Combine(backups, record.Id), file.RelativePath))).ToArray();
            if (kept.Length != record.Files.Count)
                await writer.WriteAsync(ContainedPath(backups, Path.Combine(record.Id, "manifest.json")), JsonSerializer.SerializeToUtf8Bytes(record with { Files = kept }), token).ConfigureAwait(false);
        }
        foreach (string path in removed) { token.ThrowIfCancellationRequested(); File.Delete(path); }
        return removed.Count;
    }

    public static bool SameEncryptedDrawings(IReadOnlyList<EncryptedBackupDrawing> reviewed, IReadOnlyList<EncryptedBackupDrawing> current) =>
        reviewed.Count == current.Count && current.All(file => reviewed.Contains(file));

    private static bool IsId(string id) => Guid.TryParseExact(id, "N", out _);
    private static string ContainedPath(string parent, string relative)
    {
        return ContainedStoragePath.Resolve(parent, relative);
    }
}
