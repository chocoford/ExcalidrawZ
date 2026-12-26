using ExcalidrawZ.Storage.Documents;
using ExcalidrawZ.App.ViewModels;
using Microsoft.UI.Xaml.Controls;
using Windows.Security.Credentials;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private static string SecurityDirectory => Path.Combine(AppProfile.DataRoot, "security");
    private string[] ProtectedStorageRoots => [libraryRootPath, Path.GetDirectoryName(libraryCatalog.DatabasePath)!, Path.Combine(SecurityDirectory, "..", "history"), Path.Combine(SecurityDirectory, "..", "presentation"), LibraryBackupPath, Path.Combine(SecurityDirectory, "..", "ai", "conversations")];
    private sealed record PendingFileLock(string Path, string ContentId);
    private static string PendingFileLockPath => Path.Combine(SecurityDirectory, "pending-file-lock.json");
    private static RecoveryKeyMigration OpenRecoveryKeyMigration(LibraryCatalog? catalog = null) =>
        new(Path.Combine(SecurityDirectory, "key-migration"), new AtomicFileDocumentStore(), catalog);
    private async Task CompletePendingFileLockAsync(PendingFileLock job, string key)
    {
        if (!libraryWorkspace.IsInLibrary(job.Path)) throw new IOException(AppText.Get("ThePendingLockIsOutside_d9e8bfa"));
        _ = ContainedStoragePath.Resolve(libraryRootPath, Path.GetRelativePath(libraryRootPath, job.Path));
        string? coverKey = GetFileCoverDiskKey(job.Path);
        await documentStore.LockAsync(job.Path, key, async (id, recovery) =>
        {
            await fileHistoryStore.ProtectAsync(job.Path, recovery);
            await presentationStore.ProtectAsync(job.Path, recovery, id);
            using LibraryBackupStore backups = new(libraryRootPath, LibraryBackupPath, new AtomicFileDocumentStore(), catalog: libraryCatalog);
            await backups.ProtectDrawingAsync(job.Path, recovery, id);
            await aiConversations.ProtectRelatedAsync(job.Path, recovery);
            if (coverKey is not null) await fileCoverDiskCache.RemoveAsync(coverKey);
        }, contentId: job.ContentId);
        if (coverKey is not null) await fileCoverDiskCache.RemoveAsync(coverKey);
        SetFileCoverAccess(job.Path, FileCoverAccess.Locked);
        File.Delete(PendingFileLockPath);
    }
    private async Task ResumePendingFileLockAsync(CancellationToken token)
    {
        if (!File.Exists(PendingFileLockPath)) return;
        var job = System.Text.Json.JsonSerializer.Deserialize<PendingFileLock>(await File.ReadAllTextAsync(PendingFileLockPath, token)) ?? throw new IOException(AppText.Get("ThePendingLockOperationIs_785c85a"));
        await CompletePendingFileLockAsync(job, SavedRecoveryKey() ?? throw new IOException(AppText.Get("ThePendingLockNeedsThe_cc25f55")));
    }
    private async Task RotateRecoveryKeyAsync(string[] unlockedKeys, int unlockedFileCount)
    {
        if (unlockedKeys.Length == 0) return;
        long generation = unlockGeneration;
        string? primaryAtStart = SavedRecoveryKey();
        string oldKey = primaryAtStart ?? unlockedKeys[0];
        _ = await CreateRecoveryKeyAsync(save: false, resettingFileCount: unlockedFileCount, apply: async nextKey =>
        {
            if (generation != unlockGeneration || systemSessionLocked) throw new OperationCanceledException("The unlock session ended. Unlock your drawings again before resetting the key.");
            if (!await FlushCurrentDocumentAsync() || !await FlushPresentationSettingsAsync()) throw new IOException(AppText.Get("SaveYourChangesBeforeResetting_3aa05bf"));
            aiTurn?.Cancel(); await aiRunning; await RelockDrawingsAsync(); generation = unlockGeneration;
            var protection = LibraryBackupStore.ProtectionGate(libraryRootPath); await protection.WaitAsync();
            var migration = OpenRecoveryKeyMigration(libraryCatalog);
            RootGrid.IsHitTestVisible = false;
            try
            {
                var token = securityAccessCancellation.Token;
                using var lease = await migration.AcquireLeaseAsync(token);
                await documentSaveGate.WaitAsync(token);
                try
                {
                    if (!migration.IsPending)
                    {
                        if (SavedRecoveryKey() != primaryAtStart)
                            throw new IOException(AppText.Get("RecoveryKeyUpdateCouldNot_4f1f310") + AppText.Get("TryAgain_d8b8392"));
                        await ResumePendingFileLockAsync(token);
                        recoveryVault.Add(new PasswordCredential(RecoveryVaultResource, "rotation-previous", oldKey));
                        recoveryVault.Add(new PasswordCredential(RecoveryVaultResource, "rotation-next", nextKey));
                        await migration.PrepareAsync(ProtectedStorageRoots, oldKey, nextKey, additionalKeys: unlockedKeys, token);
                    }
                    string committedKey = await ResumeRecoveryMigrationAsync(migration, expectedKey: nextKey, token) ??
                        throw new IOException(AppText.Get("TheRecoveryKeyUpdateNeeds_04559c9"));
                    await SecurityLibrary.UnlockMatchingAsync(committedKey, securityAccessCancellation.Token);
                    unlockSession.ActivateRecoveryKey(committedKey);
                    ViewModel.StatusText = AppText.Get("RecoveryKeyUpdated_47a9461");
                }
                finally { documentSaveGate.Release(); }
            }
            finally { RootGrid.IsHitTestVisible = !migration.IsPending; protection.Release(); }
        });
    }

    private async Task ResumeSecurityChangesAsync()
    {
        var migration = OpenRecoveryKeyMigration();
        var token = securityAccessCancellation.Token;
        using var lease = await migration.AcquireLeaseAsync(token);
        await ResumePendingFileLockAsync(token);
        await ResumeRecoveryMigrationAsync(migration, expectedKey: null, token);
    }

    private async Task<string?> ResumeRecoveryMigrationAsync(RecoveryKeyMigration migration, string? expectedKey, CancellationToken token)
    {
        if (!migration.IsPending) return null;
        PasswordCredential next;
        try { next = recoveryVault.Retrieve(RecoveryVaultResource, "rotation-next"); next.RetrievePassword(); }
        catch (System.Runtime.InteropServices.COMException) { throw new IOException(AppText.Get("TheRecoveryKeyUpdateNeeds_04559c9")); }
        string key = next.Password;
        if (expectedKey is not null && key != expectedKey)
            throw new IOException(AppText.Get("TheRecoveryKeyUpdateNeeds_04559c9"));
        await migration.ResumeAsync(ProtectedStorageRoots, () => SaveRecoveryKey(key), token);
        try { recoveryVault.Remove(next); } catch (System.Runtime.InteropServices.COMException) { }
        try { recoveryVault.Remove(recoveryVault.Retrieve(RecoveryVaultResource, "rotation-previous")); } catch (System.Runtime.InteropServices.COMException) { }
        documentStore.RelockAll(); aiConversations.RelockAll(); unlockSession.End(); editedPresentationConfigurations.Clear(); LoadDefaultLibraryDocuments();
        return key;
    }
}
