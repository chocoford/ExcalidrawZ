using ExcalidrawZ.Storage.Documents;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.App.ViewModels;
using Microsoft.UI.Xaml;
using Windows.Security.Credentials.UI;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private readonly SemaphoreSlim securitySettingsActionGate = new(1, 1);
    private CancellationTokenSource securityAccessCancellation = new();
    private LockedContentLibrary SecurityLibrary => new(libraryCatalog, documentStore);

    private Views.SecuritySettingsView CreateSecuritySettings()
    {
        Views.SecuritySettingsView panel = new(); panel.SetLoading(true);
        securitySettingsPage = panel;
        bool entered = false;
        panel.Loaded += async (_, _) =>
        {
            if (entered) return; entered = true;
            await RunSecurityActionAsync(panel, async () =>
            {
                if (unlockSession.RecoveryKey is { } active)
                {
                    try { await SecurityLibrary.UnlockMatchingAsync(active, securityAccessCancellation.Token); }
                    catch (Exception error) when (error is System.Security.Cryptography.CryptographicException or InvalidDataException) { }
                }
                await RefreshSecuritySettingsAsync(panel);
                var files = await SecurityLibrary.ListAsync();
                if (ReferenceEquals(securitySettingsPage, panel) && files.Count > 0 && !files.Any(file => file.IsUnlocked))
                    await UnlockSecurityWithSystemAsync(automatic: true);
            });
        };
        panel.Unloaded += (_, _) => { if (ReferenceEquals(securitySettingsPage, panel)) securitySettingsPage = null; };
        panel.UnlockRequested += system => _ = RunSecurityActionAsync(panel, () => system ? UnlockSecurityWithSystemAsync() : RequestSecurityUnlockAsync(useRecoveryKey: true));
        panel.UnlockFileRequested += file => _ = RunSecurityActionAsync(panel, () => RequestSecurityUnlockAsync(file));
        panel.LockRequested += () => _ = RunSecurityActionAsync(panel, RelockDrawingsAsync);
        panel.ResetKeyRequested += () => _ = RunSecurityActionAsync(panel, ResetSecurityRecoveryKeyAsync);
        panel.LostKeyRequested += () => _ = RunSecurityActionAsync(panel, ShowLostRecoveryKeyAsync);
        panel.RemoveLockRequested += file => _ = RunSecurityActionAsync(panel, () => RemoveSecurityFileLockAsync(file));
        return panel;
    }

    private async Task RefreshSecuritySettingsAsync(Views.SecuritySettingsView panel)
    {
        long generation = unlockGeneration;
        var files = await SecurityLibrary.ListAsync();
        if (isDisposed || !ReferenceEquals(securitySettingsPage, panel)) return;
        if (generation != unlockGeneration) files = files.Select(file => file with { IsUnlocked = false }).ToArray();
        var accessByPath = files.ToDictionary(file => file.Path, file => file.IsUnlocked
            ? FileCoverAccess.TemporarilyUnlocked : FileCoverAccess.Locked, StringComparer.OrdinalIgnoreCase);
        foreach (var document in CoverDocuments)
            if (accessByPath.TryGetValue(document.Path, out var access)) document.SetCoverAccess(access);
        QueueMissingFileCovers();
        panel.SetFiles(files); panel.SetLoading(false);
        panel.SetSystemUnlockAvailable(SavedRecoveryKey() is not null && await UserConsentVerifier.CheckAvailabilityAsync() == UserConsentVerifierAvailability.Available);
    }

    private async Task RunSecurityActionAsync(Views.SecuritySettingsView panel, Func<Task> action)
    {
        await securitySettingsActionGate.WaitAsync();
        if (isDisposed || !ReferenceEquals(securitySettingsPage, panel)) { securitySettingsActionGate.Release(); return; }
        panel.SetBusy(true); panel.SetError(null);
        try { await automaticRelockTask; await action(); }
        catch (OperationCanceledException) { }
        catch (Exception error) { panel.SetError(error.Message); }
        finally
        {
            try { await RefreshSecuritySettingsAsync(panel); }
            catch (Exception error) { panel.SetError(error.Message); }
            panel.SetLoading(false); panel.SetBusy(false); securitySettingsActionGate.Release();
        }
    }

    private async Task UnlockSecurityWithSystemAsync(bool automatic = false)
    {
        var availability = await SystemUnlockAvailabilityAsync();
        if (!automatic && !availability.Available && unlockSession.RecoveryKey is null) throw new InvalidOperationException(availability.Fallback);
        ContentUnlockFlow flow = new(() => unlockSession.RecoveryKey, ct => AuthenticateRecoveryKeyAsync(null, ct), (key, _) => UnlockSecurityWithKeyAsync(key));
        await flow.TryAutomaticAsync(availability.Available, securityAccessCancellation.Token);
    }

    private Task<string?> RequestSecurityUnlockAsync(LockedLibraryFile? file = null, bool useRecoveryKey = false) =>
        RequestRecoveryKeyAsync(useRecoveryKey ? AppText.Get("UseRecoveryKey_b10a76e") : AppText.Get("UnlockFile_818573e"), file is null ? AppText.Get("UnlockToViewAndManage_9598d8f") : AppText.Format("UnlockToContinue_eb7480e", file.Name), allowSaved: !useRecoveryKey,
            validate: key => UnlockSecurityWithKeyAsync(key, file), deleteLockedFile: file is null ? null : () => DeleteSecurityFileAsync(file));

    private async Task UnlockSecurityWithKeyAsync(string key, LockedLibraryFile? file = null)
    {
        long generation = unlockGeneration;
        var token = securityAccessCancellation.Token;
        if (systemSessionLocked) throw new OperationCanceledException();
        if (file is not null) await documentStore.UnlockAsync(file.Path, key, token);
        await SecurityLibrary.UnlockMatchingAsync(key, token);
        token.ThrowIfCancellationRequested();
        if (generation != unlockGeneration) throw new OperationCanceledException();
        SaveRecoveryKey(key); unlockSession.ActivateRecoveryKey(key);
    }

    private async Task RemoveSecurityFileLockAsync(LockedLibraryFile file)
    {
        if (!await FlushCurrentDocumentAsync() || !await FlushPresentationSettingsAsync()) return;
        var token = securityAccessCancellation.Token;
        var protection = LibraryBackupStore.ProtectionGate(libraryRootPath); await protection.WaitAsync(token);
        try
        {
            await documentSaveGate.WaitAsync(token);
            try
            {
                await documentStore.RemoveLockAsync(file.Path, async (id, key) =>
                {
                    await fileHistoryStore.RemoveProtectionAsync(file.File.ItemId, key, token);
                    await presentationStore.RemoveProtectionAsync(file.File.ItemId, key, id, token);
                }, token);
                SetFileCoverAccess(file.Path, FileCoverAccess.Plaintext);
                if (localCanvasSession.DocumentPath is { } current && Path.GetFullPath(current).Equals(file.Path, StringComparison.OrdinalIgnoreCase))
                {
                    string version = (await documentStore.ReadAsync(file.Path, token)).Version;
                    localCanvasSession.SetDocumentBaseline(localCanvasSession.DocumentBase, version);
                    localCanvasSession.DocumentProtectionId = null;
                }
            }
            finally { documentSaveGate.Release(); }
        }
        finally { protection.Release(); }
        LoadDefaultLibraryDocuments(); RefreshTrash(); QueueMissingFileCovers();
    }

    private async Task ResetSecurityRecoveryKeyAsync()
    {
        var files = await SecurityLibrary.ListAsync();
        while (files.FirstOrDefault(file => !file.IsUnlocked) is { } locked)
        {
            if (await RequestSecurityUnlockAsync(locked) is null && File.Exists(locked.Path)) return;
            files = await SecurityLibrary.ListAsync();
        }
        if (files.Count == 0) return;
        string[] keys = files.Select(file => documentStore.RecoveryKeyFor(file.Path)).OfType<string>().Distinct().ToArray();
        await RotateRecoveryKeyAsync(keys, files.Count);
    }

    private async Task DeleteSecurityFileAsync(LockedLibraryFile file)
    {
        if (!await FlushCurrentDocumentAsync() || !await FlushPresentationSettingsAsync()) return;
        var protection = LibraryBackupStore.ProtectionGate(libraryRootPath); await protection.WaitAsync();
        try
        {
            await documentSaveGate.WaitAsync();
            try { await SecurityLibrary.DeleteFileAsync(file, fileHistoryStore); }
            finally { documentSaveGate.Release(); }
        }
        finally { protection.Release(); }
        if (localCanvasSession.DocumentPath is { } path && path.Equals(file.Path, StringComparison.OrdinalIgnoreCase))
        {
            if (ReferenceEquals(activeCanvasSession, localCanvasSession)) ResetCurrentDocumentState();
            else localCanvasSession.ResetDocumentSync();
            localCanvasSession.DocumentPath = null;
            securityLockedDocumentPath = null;
        }
        LoadDefaultLibraryDocuments(); RefreshTrash();
    }
}
