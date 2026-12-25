using System.Text.Json;
using ExcalidrawZ.Domain.Presentation;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Storage.Documents;

namespace ExcalidrawZ.Storage.Presentation;

public sealed class PresentationConfigurationStore(string path, IAtomicDocumentStore? documentWriter = null) : IDisposable
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly IAtomicDocumentStore writer = documentWriter ?? new AtomicFileDocumentStore();
    public Func<string, byte[], byte[]>? EncodeConfiguration { get; set; }
    public Func<string, byte[], byte[]>? DecodeConfiguration { get; set; }
    public LibraryCatalog? Catalog { get; set; }

    public static string FileKey(string filePath) => "file:" + Path.GetFullPath(filePath).ToUpperInvariant();
    public static string RoomKey(string roomId) => "room:" + roomId;
    public void Dispose() => gate.Dispose();

    public async Task<PresentationConfiguration> LoadAsync(string key, CancellationToken token = default)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            using var lease = await StorageFileLease.AcquireAsync(path + ".lock", token).ConfigureAwait(false);
            var entries = await ReadAsync(token).ConfigureAwait(false);
            if (!entries.TryGetValue(key, out var value)) return new();
            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(value.GetRawText());
            if (key.StartsWith("file:", StringComparison.Ordinal)) bytes = DecodeConfiguration?.Invoke(key[5..], bytes) ?? bytes;
            var configuration = JsonSerializer.Deserialize<PresentationConfiguration>(bytes, Options) ?? throw new InvalidDataException("Invalid presentation settings.");
            Validate(configuration); return configuration;
        }
        finally { gate.Release(); }
    }

    public async Task SaveAsync(string key, PresentationConfiguration configuration, CancellationToken token = default)
    {
        Validate(configuration);
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            using var lease = await StorageFileLease.AcquireAsync(path + ".lock", token).ConfigureAwait(false);
            var entries = await ReadAsync(token).ConfigureAwait(false);
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(configuration with { Pages = configuration.Pages.Select(page => page.Normalize()).ToArray() }, Options);
            if (key.StartsWith("file:", StringComparison.Ordinal)) bytes = EncodeConfiguration?.Invoke(key[5..], bytes) ?? bytes;
            entries[key] = JsonSerializer.Deserialize<JsonElement>(bytes);
            await WriteAsync(entries, token).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }

    public async Task RelocateAsync(string oldPath, string newPath, CancellationToken token = default)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            using var lease = await StorageFileLease.AcquireAsync(path + ".lock", token).ConfigureAwait(false);
            var entries = await ReadAsync(token).ConfigureAwait(false);
            string oldRoot = Path.GetFullPath(oldPath), newRoot = Path.GetFullPath(newPath);
            var moved = entries.Where(pair => IsUnder(pair.Key, oldRoot)).ToArray();
            foreach (var pair in moved) entries.Remove(pair.Key);
            foreach (var pair in moved)
            {
                string source = pair.Key[5..];
                string destination = FileKey(source.Equals(oldRoot, StringComparison.OrdinalIgnoreCase)
                    ? newRoot : Path.Combine(newRoot, Path.GetRelativePath(oldRoot, source)));
                if (entries.ContainsKey(destination)) throw new IOException("The destination already has presentation settings.");
                entries[destination] = pair.Value;
            }
            if (moved.Length > 0) await WriteAsync(entries, token).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }

    public async Task CopyAsync(string sourcePath, string destinationPath, CancellationToken token = default)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            using var lease = await StorageFileLease.AcquireAsync(path + ".lock", token).ConfigureAwait(false);
            var entries = await ReadAsync(token).ConfigureAwait(false);
            if (!entries.TryGetValue(FileKey(sourcePath), out var configuration)) return;
            entries[FileKey(destinationPath)] = configuration;
            await WriteAsync(entries, token).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }

    public async Task RemoveUnderAsync(string filePath, CancellationToken token = default)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            using var lease = await StorageFileLease.AcquireAsync(path + ".lock", token).ConfigureAwait(false);
            var entries = await ReadAsync(token).ConfigureAwait(false);
            foreach (string key in entries.Keys.Where(key => IsUnder(key, Path.GetFullPath(filePath))).ToArray()) entries.Remove(key);
            await WriteAsync(entries, token).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }

    private static bool IsUnder(string key, string root) => key.StartsWith("file:", StringComparison.Ordinal) &&
        (key[5..].Equals(root, StringComparison.OrdinalIgnoreCase) || key[5..].StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));

    public async Task ProtectAsync(string filePath, string recoveryKey, string contentId, CancellationToken token = default)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            using var lease = await StorageFileLease.AcquireAsync(path + ".lock", token).ConfigureAwait(false);
            var entries = await ReadAsync(token).ConfigureAwait(false); string key = FileKey(filePath);
            if (!entries.TryGetValue(key, out var value)) return;
            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(value.GetRawText());
            if (LockedContentEnvelope.IsLocked(bytes)) return;
            entries[key] = JsonSerializer.Deserialize<JsonElement>(LockedContentEnvelope.Encrypt(bytes, recoveryKey, "presentation", contentId));
            await WriteAsync(entries, token).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }

    public async Task<JsonElement?> ExportEntryAsync(string filePath, CancellationToken token = default)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            using var lease = await StorageFileLease.AcquireAsync(path + ".lock", token).ConfigureAwait(false);
            return (await ReadAsync(token).ConfigureAwait(false)).TryGetValue(FileKey(filePath), out var value) ? value : null;
        }
        finally { gate.Release(); }
    }

    public async Task RemoveProtectionAsync(Guid itemId, string recoveryKey, string contentId, CancellationToken token = default)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            using var lease = await StorageFileLease.AcquireAsync(path + ".lock", token).ConfigureAwait(false);
            _ = await ReadAsync(token).ConfigureAwait(false);
            if (Catalog?.ReadItemMetadata(itemId, "presentation") is not { } bytes || !LockedContentEnvelope.IsLocked(bytes)) return;
            byte[] clear = LockedContentEnvelope.Decrypt(bytes, recoveryKey, "presentation", contentId);
            try
            {
                Validate(JsonSerializer.Deserialize<PresentationConfiguration>(clear, Options) ?? throw new InvalidDataException("Invalid presentation settings."));
                Catalog.WriteItemMetadata(itemId, "presentation", clear);
            }
            finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(clear); }
        }
        finally { gate.Release(); }
    }
    public async Task ImportEntryAsync(string filePath, JsonElement value, CancellationToken token = default)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            using var lease = await StorageFileLease.AcquireAsync(path + ".lock", token).ConfigureAwait(false);
            var entries = await ReadAsync(token).ConfigureAwait(false);
            if (!LockedContentEnvelope.IsLocked(System.Text.Encoding.UTF8.GetBytes(value.GetRawText())))
                Validate(value.Deserialize<PresentationConfiguration>(Options) ?? throw new InvalidDataException("Invalid presentation settings."));
            entries[FileKey(filePath)] = value.Clone(); await WriteAsync(entries, token).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }

    private async Task<Dictionary<string, JsonElement>> ReadAsync(CancellationToken token)
    {
        var entries = File.Exists(path)
            ? JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(await File.ReadAllTextAsync(path, token).ConfigureAwait(false), Options)
                ?? throw new InvalidDataException("Invalid presentation settings.")
            : new();
        ValidateEntries(entries);
        entries = LibraryMetadataIndex.Merge(Catalog, "presentation", entries, FilePath, FileKey, Options);
        ValidateEntries(entries);
        return entries;
    }

    private static string? FilePath(string key) => key.StartsWith("file:", StringComparison.Ordinal) ? key[5..] : null;

    private static void ValidateEntries(Dictionary<string, JsonElement> entries)
    {
        foreach (var configuration in entries.Values)
        {
            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(configuration.GetRawText());
            if (LockedContentEnvelope.IsLocked(bytes)) _ = LockedContentEnvelope.Inspect(bytes);
            else Validate(configuration.Deserialize<PresentationConfiguration>(Options) ?? throw new InvalidDataException("Invalid presentation settings."));
        }
    }

    private static void Validate(PresentationConfiguration configuration)
    {
        if (configuration is null || configuration.Version != 1 || configuration.Pages is null || configuration.Pages.Count > 10000 ||
            configuration.Pages.Any(page => page is null || string.IsNullOrWhiteSpace(page.FrameId) || page.FrameId.Length > 1024 || (page.SpeakerNotes?.Length ?? 0) > 100000))
            throw new InvalidDataException("Invalid or unsupported presentation settings. The saved data was not replaced.");
    }

    private Task WriteAsync(Dictionary<string, JsonElement> entries, CancellationToken token) =>
        writer.WriteAsync(path, JsonSerializer.SerializeToUtf8Bytes(
            LibraryMetadataIndex.Save(Catalog, "presentation", entries, FilePath, Options), Options), token);
}
