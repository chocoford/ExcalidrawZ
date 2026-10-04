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

    public static string FileKey(string filePath) => "file:" + Path.GetFullPath(filePath).ToUpperInvariant();
    public static string RoomKey(string roomId) => "room:" + roomId;
    public void Dispose() => gate.Dispose();

    public async Task<PresentationConfiguration> LoadAsync(string key, CancellationToken token = default)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try { return (await ReadAsync(token).ConfigureAwait(false)).GetValueOrDefault(key, new()); }
        finally { gate.Release(); }
    }

    public async Task SaveAsync(string key, PresentationConfiguration configuration, CancellationToken token = default)
    {
        Validate(configuration);
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var entries = await ReadAsync(token).ConfigureAwait(false);
            entries[key] = configuration with { Pages = configuration.Pages.Select(page => page.Normalize()).ToArray() };
            await WriteAsync(entries, token).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }

    public async Task RelocateAsync(string oldPath, string newPath, CancellationToken token = default)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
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
            var entries = await ReadAsync(token).ConfigureAwait(false);
            foreach (string key in entries.Keys.Where(key => IsUnder(key, Path.GetFullPath(filePath))).ToArray()) entries.Remove(key);
            await WriteAsync(entries, token).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }

    private static bool IsUnder(string key, string root) => key.StartsWith("file:", StringComparison.Ordinal) &&
        (key[5..].Equals(root, StringComparison.OrdinalIgnoreCase) || key[5..].StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));

    private async Task<Dictionary<string, PresentationConfiguration>> ReadAsync(CancellationToken token)
    {
        var entries = File.Exists(path)
            ? JsonSerializer.Deserialize<Dictionary<string, PresentationConfiguration>>(await File.ReadAllTextAsync(path, token).ConfigureAwait(false), Options)
                ?? throw new InvalidDataException("Invalid presentation settings.")
            : new();
        foreach (var configuration in entries.Values) Validate(configuration);
        return new(entries, StringComparer.Ordinal);
    }

    private static void Validate(PresentationConfiguration configuration)
    {
        if (configuration is null || configuration.Version != 1 || configuration.Pages is null || configuration.Pages.Count > 10000 ||
            configuration.Pages.Any(page => page is null || string.IsNullOrWhiteSpace(page.FrameId) || page.FrameId.Length > 1024 || (page.SpeakerNotes?.Length ?? 0) > 100000))
            throw new InvalidDataException("Invalid or unsupported presentation settings. The saved data was not replaced.");
    }

    private Task WriteAsync(Dictionary<string, PresentationConfiguration> entries, CancellationToken token) =>
        writer.WriteAsync(path, JsonSerializer.SerializeToUtf8Bytes(entries, Options), token);
}
