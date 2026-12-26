using System.Text.Json;
using System.Text.Json.Nodes;
using ExcalidrawZ.Domain.Documents;

namespace ExcalidrawZ.Storage.AI;

public sealed record AiConversation(string Id, string Title, DateTimeOffset UpdatedAt, string Model, JsonArray Messages,
    string[] FileOrigins, AiConversationRoute? Route = null);

public sealed record AiConversationRoute(string Mode, string? ConnectionId = null, string? Endpoint = null,
    string? Provider = null, string? SchemeId = null, string? ProfileId = null);
public sealed record AiConversationSummary(string Id, string Title, DateTimeOffset UpdatedAt);
public sealed class LockedConversationException() : IOException("This conversation is locked. Enter its recovery key to view it.");

public sealed class AiConversationStore(string directory, IAtomicDocumentStore writer) : IDisposable
{
    private const string LockedSummaryTitle = "Locked conversation";
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> unlocked = new(StringComparer.Ordinal);
    private volatile bool readsRevoked;
    private readonly object accessSync = new();
    private long accessEpoch;
    public void RevokeReadAccess() { lock (accessSync) { accessEpoch++; readsRevoked = true; } }
    public bool HasUnlockedContent => !unlocked.IsEmpty;
    public bool IsSaved(string id) => File.Exists(PathFor(id));
    public bool IsLocked(string id) => File.Exists(PathFor(id)) && LockedContentEnvelope.IsLocked(File.ReadAllBytes(PathFor(id)));
    public void RelockAll() { lock (accessSync) { accessEpoch++; unlocked.Clear(); readsRevoked = false; } }
    public void Dispose() { unlocked.Clear(); gate.Dispose(); }
    private string IndexPath => Path.Combine(directory, "index.json");
    private string PathFor(string id) => Guid.TryParseExact(id, "N", out _) ? Path.Combine(directory, id + ".json") : throw new ArgumentException("Invalid conversation identifier.", nameof(id));

    public async Task<IReadOnlyList<AiConversationSummary>> ListAsync(CancellationToken token = default)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try { return (await ReadIndexAsync(token).ConfigureAwait(false)).OrderByDescending(item => item.UpdatedAt).ToArray(); }
        finally { gate.Release(); }
    }
    public async Task<AiConversation?> LoadAsync(string id, string? recoveryKey = null, CancellationToken token = default)
    {
        long epoch = Volatile.Read(ref accessEpoch);
        string path = PathFor(id); if (!File.Exists(path)) return null;
        byte[] bytes = await File.ReadAllBytesAsync(path, token).ConfigureAwait(false);
        if (LockedContentEnvelope.IsLocked(bytes))
        {
            if (readsRevoked && recoveryKey is null) throw new LockedConversationException();
            string key = recoveryKey ?? unlocked.GetValueOrDefault(id) ?? throw new LockedConversationException();
            bytes = LockedContentEnvelope.Decrypt(bytes, key, "aiConversation", id);
            lock (accessSync)
            {
                if (epoch != accessEpoch || token.IsCancellationRequested)
                {
                    System.Security.Cryptography.CryptographicOperations.ZeroMemory(bytes);
                    token.ThrowIfCancellationRequested();
                    throw new LockedConversationException();
                }
                if (recoveryKey is not null) { if (readsRevoked) unlocked.Clear(); readsRevoked = false; }
                unlocked[id] = key;
            }
        }
        var conversation = JsonSerializer.Deserialize<AiConversation>(bytes) ?? throw new InvalidDataException("The conversation is damaged.");
        if (conversation.Id != id || conversation.Messages is null) throw new InvalidDataException("The conversation identity is invalid.");
        return conversation;
    }
    public async Task SaveAsync(AiConversation conversation, CancellationToken token = default)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            string path = PathFor(conversation.Id);
            bool protectedContent = File.Exists(path) && LockedContentEnvelope.IsLocked(await File.ReadAllBytesAsync(path, token).ConfigureAwait(false));
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(conversation);
            if (protectedContent) bytes = LockedContentEnvelope.Encrypt(bytes, unlocked.GetValueOrDefault(conversation.Id) ?? throw new LockedConversationException(), "aiConversation", conversation.Id);
            var index = await ReadIndexAsync(token).ConfigureAwait(false);
            await writer.WriteAsync(path, bytes, token).ConfigureAwait(false);
            index.RemoveAll(item => item.Id == conversation.Id); index.Add(new(conversation.Id, protectedContent ? LockedSummaryTitle : conversation.Title, conversation.UpdatedAt));
            await writer.WriteAsync(IndexPath, JsonSerializer.SerializeToUtf8Bytes(index), token).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }
    public async Task DeleteAsync(string id, CancellationToken token = default)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var index = await ReadIndexAsync(token).ConfigureAwait(false); index.RemoveAll(item => item.Id == id);
            await writer.WriteAsync(IndexPath, JsonSerializer.SerializeToUtf8Bytes(index), token).ConfigureAwait(false); File.Delete(PathFor(id));
        }
        finally { gate.Release(); }
    }
    public async Task ProtectRelatedAsync(string filePath, string key, CancellationToken token = default)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var index = await ReadIndexAsync(token).ConfigureAwait(false);
            for (int offset = 0; offset < index.Count; offset++)
            {
                var item = index[offset];
                string path = PathFor(item.Id); if (!File.Exists(path)) continue;
                byte[] bytes = await File.ReadAllBytesAsync(path, token).ConfigureAwait(false);
                if (LockedContentEnvelope.IsLocked(bytes))
                {
                    await MaskSummaryAsync(index, offset, token).ConfigureAwait(false);
                    continue;
                }
                var conversation = JsonSerializer.Deserialize<AiConversation>(bytes);
                if (conversation?.FileOrigins.Any(origin => origin.Equals(filePath, StringComparison.OrdinalIgnoreCase)) != true) continue;
                byte[] encrypted = LockedContentEnvelope.Encrypt(bytes, key, "aiConversation", item.Id);
                await MaskSummaryAsync(index, offset, token).ConfigureAwait(false);
                await writer.WriteAsync(path, encrypted, token).ConfigureAwait(false);
            }
        }
        finally { gate.Release(); }
    }
    public async Task LockAsync(string id, string key, CancellationToken token = default)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var index = await ReadIndexAsync(token).ConfigureAwait(false); string path = PathFor(id);
            byte[] bytes = await File.ReadAllBytesAsync(path, token).ConfigureAwait(false);
            byte[]? encrypted = LockedContentEnvelope.IsLocked(bytes) ? null : LockedContentEnvelope.Encrypt(bytes, key, "aiConversation", id);
            await MaskSummaryAsync(index, index.FindIndex(item => item.Id == id), token).ConfigureAwait(false);
            if (encrypted is not null) await writer.WriteAsync(path, encrypted, token).ConfigureAwait(false);
            unlocked.TryRemove(id, out _);
        }
        finally { gate.Release(); }
    }

    private async Task MaskSummaryAsync(List<AiConversationSummary> index, int offset, CancellationToken token)
    {
        if (offset < 0 || index[offset].Title == LockedSummaryTitle) return;
        // Publish the redacted title before replacing the conversation with its encrypted envelope.
        index[offset] = index[offset] with { Title = LockedSummaryTitle };
        await writer.WriteAsync(IndexPath, JsonSerializer.SerializeToUtf8Bytes(index), token).ConfigureAwait(false);
    }

    private async Task<List<AiConversationSummary>> ReadIndexAsync(CancellationToken token) => File.Exists(IndexPath)
        ? JsonSerializer.Deserialize<List<AiConversationSummary>>(await File.ReadAllTextAsync(IndexPath, token).ConfigureAwait(false)) ?? throw new InvalidDataException("The conversation index is damaged.") : [];
}
