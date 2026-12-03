using ExcalidrawZ.Storage.Documents;
using ExcalidrawZ.App.ViewModels;
using Microsoft.UI.Xaml.Controls;
using Windows.Security.Credentials;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private static string SecurityDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ExcalidrawZ", "security");
    private string[] ProtectedStorageRoots => [libraryRootPath, Path.GetDirectoryName(libraryCatalog.DatabasePath)!, Path.Combine(SecurityDirectory, "..", "history"), Path.Combine(SecurityDirectory, "..", "presentation"), LibraryBackupPath, Path.Combine(SecurityDirectory, "..", "ai", "conversations")];
    private sealed record PendingFileLock(string Path, string ContentId);
    private static string PendingFileLockPath => Path.Combine(SecurityDirectory, "pending-file-lock.json");
    private async Task CompletePendingFileLockAsync(PendingFileLock job, string key)
    {
        if (!libraryWorkspace.IsInLibrary(job.Path)) throw new IOException("The pending lock is outside My Files.");
        _ = ContainedStoragePath.Resolve(libraryRootPath, Path.GetRelativePath(libraryRootPath, job.Path));
        await documentStore.LockAsync(job.Path, key, async (id, recovery) =>
        {
            await fileHistoryStore.ProtectAsync(job.Path, recovery);
            await presentationStore.ProtectAsync(job.Path, recovery, id);
            using LibraryBackupStore backups = new(libraryRootPath, LibraryBackupPath, new AtomicFileDocumentStore());
            await backups.ProtectDrawingAsync(job.Path, recovery, id);
            await aiConversations.ProtectRelatedAsync(job.Path, recovery);
        }, contentId: job.ContentId);
        SetFileCoverAccess(job.Path, FileCoverAccess.Locked);
        File.Delete(PendingFileLockPath);
    }
    private async Task ResumePendingFileLockAsync()
    {
        if (!File.Exists(PendingFileLockPath)) return;
        var job = System.Text.Json.JsonSerializer.Deserialize<PendingFileLock>(await File.ReadAllTextAsync(PendingFileLockPath)) ?? throw new IOException("The pending lock operation is damaged.");
        await CompletePendingFileLockAsync(job, SavedRecoveryKey() ?? throw new IOException("The pending lock needs the recovery key in this device's credential store."));
    }
    private async Task RotateRecoveryKeyAsync(string[] unlockedKeys, int unlockedFileCount)
    {
        if (unlockedKeys.Length == 0) return;
        long generation = unlockGeneration;
        string oldKey = SavedRecoveryKey() ?? unlockedKeys[0];
        _ = await CreateRecoveryKeyAsync(save: false, resettingFileCount: unlockedFileCount, apply: async nextKey =>
        {
            if (generation != unlockGeneration || systemSessionLocked) throw new OperationCanceledException("The unlock session ended. Unlock your drawings again before resetting the key.");
            if (!await FlushCurrentDocumentAsync("rotateRecovery") || !await FlushPresentationSettingsAsync()) throw new IOException("Save your changes before resetting the Recovery Key.");
            aiTurn?.Cancel(); await aiRunning; await RelockDrawingsAsync(); generation = unlockGeneration;
            var protection = LibraryBackupStore.ProtectionGate(libraryRootPath); await protection.WaitAsync();
            RecoveryKeyMigration migration = new(Path.Combine(SecurityDirectory, "key-migration"), new AtomicFileDocumentStore(), libraryCatalog);
            RootGrid.IsHitTestVisible = false;
            try
            {
                await documentSaveGate.WaitAsync();
                try
                {
                    if (!migration.IsPending)
                    {
                        recoveryVault.Add(new PasswordCredential(RecoveryVaultResource, "rotation-previous", oldKey));
                        recoveryVault.Add(new PasswordCredential(RecoveryVaultResource, "rotation-next", nextKey));
                        await migration.PrepareAsync(ProtectedStorageRoots, oldKey, nextKey, additionalKeys: unlockedKeys);
                    }
                    await ResumeRecoveryMigrationAsync();
                    await SecurityLibrary.UnlockMatchingAsync(nextKey, securityAccessCancellation.Token); unlockSession.ActivateRecoveryKey(nextKey);
                    ViewModel.StatusText = "Recovery key updated";
                }
                finally { documentSaveGate.Release(); }
            }
            finally { RootGrid.IsHitTestVisible = !migration.IsPending; protection.Release(); }
        });
    }

    private async Task ResumeRecoveryMigrationAsync()
    {
        RecoveryKeyMigration migration = new(Path.Combine(SecurityDirectory, "key-migration"), new AtomicFileDocumentStore());
        if (!migration.IsPending) return;
        PasswordCredential next;
        try { next = recoveryVault.Retrieve(RecoveryVaultResource, "rotation-next"); next.RetrievePassword(); }
        catch (System.Runtime.InteropServices.COMException) { throw new IOException("The recovery-key update needs the new key from this device's credential store. Protected files have been preserved."); }
        await migration.ResumeAsync(ProtectedStorageRoots); SaveRecoveryKey(next.Password); recoveryVault.Remove(next);
        try { recoveryVault.Remove(recoveryVault.Retrieve(RecoveryVaultResource, "rotation-previous")); } catch (System.Runtime.InteropServices.COMException) { }
        documentStore.RelockAll(); aiConversations.RelockAll(); unlockSession.End(); editedPresentationConfigurations.Clear(); LoadDefaultLibraryDocuments();
    }
}
