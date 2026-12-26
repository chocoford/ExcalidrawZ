using System.Security.Cryptography;

namespace ExcalidrawZ.Domain.Documents;

/// <summary>Reuse an authorized session, then authenticate with the OS. Manual recovery is explicit.</summary>
public sealed class ContentUnlockFlow(Func<string?> currentKey, Func<CancellationToken, Task<string?>> authenticate,
    Func<string, CancellationToken, Task> unlock)
{
    private int automaticAttempted;

    public async Task<string?> TryAutomaticAsync(bool systemAvailable, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (Interlocked.Exchange(ref automaticAttempted, 1) != 0) return null;
        if (currentKey() is { } active)
        {
            try { return await UnlockWithRecoveryKeyAsync(active, token); }
            catch (Exception error) when (error is CryptographicException or InvalidDataException or FormatException) { }
        }
        return systemAvailable ? await UnlockWithSystemAsync(token) : null;
    }

    public async Task<string?> UnlockWithSystemAsync(CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        string? key = await authenticate(token);
        token.ThrowIfCancellationRequested();
        return key is null ? null : await UnlockWithRecoveryKeyAsync(key, token);
    }

    public async Task<string> UnlockWithRecoveryKeyAsync(string key, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        byte[] parsed = LockedContentEnvelope.ParseRecoveryKey(key);
        CryptographicOperations.ZeroMemory(parsed);
        await unlock(key, token);
        token.ThrowIfCancellationRequested();
        return key;
    }
}
