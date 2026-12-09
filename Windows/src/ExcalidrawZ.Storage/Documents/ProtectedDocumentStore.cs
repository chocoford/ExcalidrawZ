using System.Collections.Concurrent;
using ExcalidrawZ.Domain.Documents;

namespace ExcalidrawZ.Storage.Documents;

public sealed class LockedDocumentException(string path) : IOException("This drawing is locked. Unlock it before opening or changing it.")
{
    public string Path { get; } = path;
}

/// <summary>Encrypts every save of an unlocked protected file; never writes cleartext as fallback.</summary>
public sealed class ProtectedDocumentStore(IAtomicDocumentStore writer) : IAtomicDocumentStore, IDisposable
{
    private readonly ConcurrentDictionary<string, string> unlocked = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> protectedPaths = new(StringComparer.OrdinalIgnoreCase);
    private volatile bool readsRevoked;
    private readonly object accessSync = new();
    private CancellationTokenSource accessLifetime = new();
    private long accessEpoch;
    private bool disposed;
    public void RevokeReadAccess() => EndAccess(revokeReads: true);
    public bool IsKnownProtected(string path) => protectedPaths.ContainsKey(Path.GetFullPath(path));
    public bool HasUnlockedContent => !unlocked.IsEmpty;
    public bool IsUnlocked(string path)
    {
        try { return !readsRevoked && RecoveryKeyFor(path) is not null; }
        catch (Exception error) when (error is InvalidDataException or System.Security.Cryptography.CryptographicException) { return false; }
    }
    public long CaptureReadAccess(string path)
    {
        long epoch = Volatile.Read(ref accessEpoch); EnsureReadAccess(path, epoch); return epoch;
    }

    public void EnsureReadAccess(string path, long epoch)
    {
        if (!IsUnlocked(path)) throw new LockedDocumentException(path);
        lock (accessSync) { if (readsRevoked || epoch != accessEpoch) throw new LockedDocumentException(path); }
    }
    public void Dispose()
    {
        lock (accessSync) { if (disposed) return; disposed = true; }
        EndAccess(revokeReads: true); unlocked.Clear(); protectedPaths.Clear(); accessLifetime.Dispose();
    }
    public void RelockAll() => EndAccess(revokeReads: false);

    private void EndAccess(bool revokeReads)
    {
        CancellationTokenSource previous;
        lock (accessSync)
        {
            accessEpoch++; readsRevoked = revokeReads;
            if (!revokeReads) unlocked.Clear();
            previous = accessLifetime; accessLifetime = new();
        }
        previous.Cancel(); previous.Dispose();
    }

    internal async Task WriteNewDocumentAsync(string path, ReadOnlyMemory<byte> content, CancellationToken token)
    {
        if (writer is AtomicFileDocumentStore)
            await AtomicFileDocumentStore.CreateNewAsync(path, content, token).ConfigureAwait(false);
        else
        {
            if (File.Exists(path) || Directory.Exists(path)) throw new IOException("The new drawing's destination already exists.");
            await writer.WriteAsync(path, content, token).ConfigureAwait(false);
        }
        protectedPaths.TryRemove(Path.GetFullPath(path), out _);
    }

    public async Task<DocumentFileContent> ReadAsync(string path, CancellationToken token = default)
    {
        DocumentFileContent raw = await DocumentFileAccess.ReadAsync(path, token).ConfigureAwait(false);
        string? protectionId = LockedContentEnvelope.IsLocked(raw.Content) ? DrawingIdentity(raw.Content).ContentId : null;
        return raw with { Content = Decode(path, raw.Content), ProtectionId = protectionId };
    }

    public async Task<string> WriteRecoveredCopyAsync(string destinationPath, byte[] clear, string? protectionId,
        CancellationToken token = default)
    {
        if (protectionId is null)
        {
            await AtomicFileDocumentStore.CreateNewAsync(destinationPath, clear, token).ConfigureAwait(false);
            return DocumentFileAccess.ComputeVersion(clear);
        }

        string key;
        CancellationTokenSource operation;
        lock (accessSync)
        {
            if (readsRevoked || !unlocked.TryGetValue(protectionId, out key!))
                throw new LockedDocumentException(destinationPath);
            operation = CancellationTokenSource.CreateLinkedTokenSource(token, accessLifetime.Token);
        }
        using (operation)
        {
            byte[] encrypted = LockedContentEnvelope.Encrypt(clear, key, "file", protectionId);
            await AtomicFileDocumentStore.CreateNewAsync(destinationPath, encrypted, operation.Token).ConfigureAwait(false);
            protectedPaths[Path.GetFullPath(destinationPath)] = 0;
            return DocumentFileAccess.ComputeVersion(encrypted);
        }
    }

    public byte[] Decode(string path, byte[] bytes)
    {
        if (!LockedContentEnvelope.IsLocked(bytes)) { protectedPaths.TryRemove(Path.GetFullPath(path), out _); return bytes; }
        protectedPaths[Path.GetFullPath(path)] = 0;
        if (readsRevoked) throw new LockedDocumentException(path);
        var identity = DrawingIdentity(bytes);
        string key = RecoveryKeyFor(path) ?? throw new LockedDocumentException(path);
        return DecodeWithAccessCheck(path, bytes, key, identity.ContentType, identity.ContentId);
    }

    public byte[] DecodeRelated(string ownerPath, byte[] bytes, string type, string id)
    {
        if (readsRevoked && IsKnownProtected(ownerPath)) throw new LockedDocumentException(ownerPath);
        if (!LockedContentEnvelope.IsLocked(bytes)) return bytes;
        string key = RecoveryKeyFor(ownerPath) ?? throw new LockedDocumentException(ownerPath);
        return DecodeWithAccessCheck(ownerPath, bytes, key, type, id);
    }

    public byte[] DecodePresentation(string ownerPath, byte[] bytes)
    {
        if (readsRevoked && IsKnownProtected(ownerPath)) throw new LockedDocumentException(ownerPath);
        if (!LockedContentEnvelope.IsLocked(bytes)) return bytes;
        string key = RecoveryKeyFor(ownerPath) ?? throw new LockedDocumentException(ownerPath);
        string id = DrawingIdentity(File.ReadAllBytes(ownerPath)).ContentId;
        return DecodeWithAccessCheck(ownerPath, bytes, key, "presentation", id);
    }

    public string? RecoveryKeyFor(string path)
    {
        if (!File.Exists(path)) return null;
        byte[] bytes = File.ReadAllBytes(path);
        if (!LockedContentEnvelope.IsLocked(bytes)) return null;
        return unlocked.GetValueOrDefault(DrawingIdentity(bytes).ContentId);
    }

    public async Task UnlockAsync(string path, string recoveryKey, CancellationToken token = default)
    {
        long epoch = Volatile.Read(ref accessEpoch);
        byte[] raw = await File.ReadAllBytesAsync(path, token).ConfigureAwait(false);
        var identity = DrawingIdentity(raw);
        byte[] clear = LockedContentEnvelope.Decrypt(raw, recoveryKey, identity.ContentType, identity.ContentId);
        try { _ = DrawingSceneImporter.Read(clear, ".excalidraw"); }
        finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(clear); }
        lock (accessSync)
        {
            token.ThrowIfCancellationRequested();
            if (epoch != accessEpoch) throw new LockedDocumentException(path);
            if (readsRevoked) unlocked.Clear();
            unlocked[identity.ContentId] = recoveryKey; readsRevoked = false;
        }
        protectedPaths[Path.GetFullPath(path)] = 0;
    }

    public async Task RemoveLockAsync(string path, Func<string, string, Task> removeRelatedLocks, CancellationToken token = default)
    {
        long epoch; CancellationToken session;
        lock (accessSync) { epoch = accessEpoch; session = accessLifetime.Token; }
        using CancellationTokenSource operation = CancellationTokenSource.CreateLinkedTokenSource(token, session);
        CancellationToken removalToken = operation.Token;
        DocumentFileContent raw = await DocumentFileAccess.ReadAsync(path, removalToken).ConfigureAwait(false);
        var identity = DrawingIdentity(raw.Content);
        string key = !readsRevoked ? RecoveryKeyFor(path) ?? throw new LockedDocumentException(path) : throw new LockedDocumentException(path);
        byte[] clear = LockedContentEnvelope.Decrypt(raw.Content, key, "file", identity.ContentId);
        try
        {
            await removeRelatedLocks(identity.ContentId, key).ConfigureAwait(false);
            if (readsRevoked || epoch != Volatile.Read(ref accessEpoch)) throw new LockedDocumentException(path);
            await DocumentFileAccess.EnsureUnchangedAsync(path, raw.Version, removalToken).ConfigureAwait(false);
            removalToken.ThrowIfCancellationRequested();
            if (readsRevoked || epoch != Volatile.Read(ref accessEpoch)) throw new LockedDocumentException(path);
            await writer.WriteAsync(path, clear, removalToken).ConfigureAwait(false);
            // Restored copies can share this content identity. Keep their authorized
            // session until the normal global relock instead of locking them as a side effect.
            protectedPaths.TryRemove(Path.GetFullPath(path), out _);
        }
        finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(clear); }
    }

    public async Task LockAsync(string path, string recoveryKey, Func<string, string, Task> protectRelated, string? contentId = null, CancellationToken token = default)
    {
        DocumentFileContent raw = await DocumentFileAccess.ReadAsync(path, token).ConfigureAwait(false);
        if (LockedContentEnvelope.IsLocked(raw.Content))
        { unlocked.TryRemove(DrawingIdentity(raw.Content).ContentId, out _); return; }
        _ = DrawingSceneImporter.Read(raw.Content, ".excalidraw");
        string id = contentId ?? Guid.NewGuid().ToString();
        byte[] encrypted = LockedContentEnvelope.Encrypt(raw.Content, recoveryKey, "file", id);
        await protectRelated(id, recoveryKey).ConfigureAwait(false);
        if (writer is AtomicFileDocumentStore)
            await AtomicFileDocumentStore.ReplaceExistingAsync(path, encrypted, raw.Version, token).ConfigureAwait(false);
        else
        {
            await DocumentFileAccess.EnsureUnchangedAsync(path, raw.Version, token).ConfigureAwait(false);
            await writer.WriteAsync(path, encrypted, token).ConfigureAwait(false);
        }
        protectedPaths[Path.GetFullPath(path)] = 0;
    }

    public byte[] EncodeRelated(string ownerPath, byte[] clear, string type, string contentId)
    {
        string? key = RecoveryKeyFor(ownerPath);
        if (key is not null)
        {
            string id = type == "presentation" ? DrawingIdentity(File.ReadAllBytes(ownerPath)).ContentId : contentId;
            return LockedContentEnvelope.Encrypt(clear, key, type, id);
        }
        if (IsKnownProtected(ownerPath) || File.Exists(ownerPath) && LockedContentEnvelope.IsLocked(File.ReadAllBytes(ownerPath))) throw new LockedDocumentException(ownerPath);
        return clear;
    }

    public async Task<string> WriteWithVersionAsync(string path, ReadOnlyMemory<byte> content, CancellationToken token = default)
    {
        byte[]? existing = File.Exists(path) ? await File.ReadAllBytesAsync(path, token).ConfigureAwait(false) : null;
        byte[] bytes = EncodeForWrite(path, content, existing);
        await writer.WriteAsync(path, bytes, token).ConfigureAwait(false);
        return DocumentFileAccess.ComputeVersion(bytes);
    }

    public async Task<string> ReplaceExistingAsync(string path, ReadOnlyMemory<byte> content, string expectedVersion,
        CancellationToken token = default)
    {
        if (writer is not AtomicFileDocumentStore)
            throw new NotSupportedException("Replacing an existing drawing requires atomic file replacement.");
        DocumentFileContent existing = await DocumentFileAccess.ReadAsync(path, token).ConfigureAwait(false);
        if (existing.Version != expectedVersion) throw new DocumentFileConflictException(path);
        byte[] bytes = EncodeForWrite(path, content, existing.Content);
        await AtomicFileDocumentStore.ReplaceExistingAsync(path, bytes, expectedVersion, token).ConfigureAwait(false);
        return DocumentFileAccess.ComputeVersion(bytes);
    }

    public async Task WriteAsync(string destinationPath, ReadOnlyMemory<byte> content, CancellationToken cancellationToken = default) =>
        _ = await WriteWithVersionAsync(destinationPath, content, cancellationToken).ConfigureAwait(false);

    public Task WriteTextAsync(string destinationPath, string text, CancellationToken cancellationToken = default) =>
        WriteAsync(destinationPath, System.Text.Encoding.UTF8.GetBytes(text), cancellationToken);

    private byte[] EncodeForWrite(string path, ReadOnlyMemory<byte> content, byte[]? existing)
    {
        if (existing is not null && LockedContentEnvelope.IsLocked(existing))
        {
            var identity = DrawingIdentity(existing);
            string key = unlocked.GetValueOrDefault(identity.ContentId) ?? throw new LockedDocumentException(path);
            return LockedContentEnvelope.Encrypt(content.ToArray(), key, "file", identity.ContentId);
        }
        if (IsKnownProtected(path)) throw new IOException(existing is null
            ? "The protected drawing is missing. Reopen or restore it before saving."
            : "The protected drawing was replaced outside the app. Reopen it before saving.");
        return content.ToArray();
    }

    private static LockedContentEnvelope.Identity DrawingIdentity(ReadOnlySpan<byte> bytes)
    {
        var identity = LockedContentEnvelope.Inspect(bytes);
        if (identity.ContentType != "file") throw new System.Security.Cryptography.CryptographicException("The encrypted content is not a drawing.");
        return identity;
    }

    private byte[] DecodeWithAccessCheck(string path, byte[] bytes, string key, string type, string id)
    {
        long epoch = Volatile.Read(ref accessEpoch);
        if (readsRevoked) throw new LockedDocumentException(path);
        byte[] clear = LockedContentEnvelope.Decrypt(bytes, key, type, id);
        if (!readsRevoked && epoch == Volatile.Read(ref accessEpoch)) return clear;
        System.Security.Cryptography.CryptographicOperations.ZeroMemory(clear); throw new LockedDocumentException(path);
    }
}
