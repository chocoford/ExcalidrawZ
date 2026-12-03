using Windows.Security.Credentials.UI;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.App.ViewModels;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private sealed class SystemUnlockUnavailableException(string message) : InvalidOperationException(message);

    private async Task<(bool Available, string? Fallback)> SystemUnlockAvailabilityAsync()
    {
        if (SavedRecoveryKey() is null)
            return (false, "No Recovery Key is saved on this device. Enter it once to enable system unlock for future use.");
        if (await UserConsentVerifier.CheckAvailabilityAsync() != UserConsentVerifierAvailability.Available)
            return (false, "Windows Hello is not available on this device. Use your Recovery Key to unlock this content.");
        return (true, null);
    }

    private async Task<string?> AuthenticateRecoveryKeyAsync(nint? owner, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var availability = await SystemUnlockAvailabilityAsync();
        if (!availability.Available) throw new SystemUnlockUnavailableException(availability.Fallback!);
        var result = await UserConsentVerifierInterop.RequestVerificationForWindowAsync(owner ?? WinRT.Interop.WindowNative.GetWindowHandle(this), "Unlock locked content in ExcalidrawZ");
        token.ThrowIfCancellationRequested();
        if (result == UserConsentVerificationResult.Canceled) return null;
        if (result is UserConsentVerificationResult.DeviceNotPresent or UserConsentVerificationResult.NotConfiguredForUser)
            throw new SystemUnlockUnavailableException("Windows Hello is not available. Use your Recovery Key instead.");
        if (result != UserConsentVerificationResult.Verified) throw new InvalidOperationException("Windows Hello could not verify your identity. Try again or use your Recovery Key.");
        return SavedRecoveryKey() ?? throw new SystemUnlockUnavailableException("No Recovery Key is saved on this device. Enter it once to enable system unlock for future use.");
    }

    private async Task UnlockDrawingWithKeyAsync(string path, string key, long generation, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (generation != unlockGeneration || systemSessionLocked) throw new OperationCanceledException();
        await documentStore.UnlockAsync(path, key, token);
        token.ThrowIfCancellationRequested();
        if (generation != unlockGeneration || systemSessionLocked) throw new OperationCanceledException();
        SaveRecoveryKey(key); unlockSession.ActivateRecoveryKey(key);
        SetFileCoverAccess(path, FileCoverAccess.TemporarilyUnlocked);
        QueueMissingFileCovers();
    }

    private async Task<(bool Unlocked, string? Message)> TryUnlockDrawingAutomaticallyAsync(string path)
    {
        long generation = unlockGeneration;
        using CancellationTokenSource operation = CancellationTokenSource.CreateLinkedTokenSource(securityAccessCancellation.Token);
        var availability = await SystemUnlockAvailabilityAsync();
        ContentUnlockFlow flow = new(() => unlockSession.RecoveryKey, ct => AuthenticateRecoveryKeyAsync(null, ct),
            (key, ct) => UnlockDrawingWithKeyAsync(path, key, generation, ct));
        try { return (await flow.TryAutomaticAsync(availability.Available, operation.Token) is not null, availability.Fallback); }
        catch (OperationCanceledException) { return (false, null); }
        catch (System.Security.Cryptography.CryptographicException) { return (false, "The key saved on this device could not unlock this drawing. Use Recovery Key to try its original key."); }
        catch (Exception error) { return (false, error.Message); }
    }
}
