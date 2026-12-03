using ExcalidrawZ.Storage.Documents;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private async Task ShowLostRecoveryKeyAsync()
    {
        var reviewed = await SecurityLibrary.ListAsync();
        using LibraryBackupStore backups = new(libraryRootPath, LibraryBackupPath, new AtomicFileDocumentStore());
        var reviewedBackups = await backups.EncryptedDrawingsAsync();
        Views.LostRecoveryKeyView body = new(reviewed.Count);
        body.SetCount(reviewed.Count, reviewedBackups.Count);
        ContentDialog dialog = new()
        {
            XamlRoot = RootGrid.XamlRoot, RequestedTheme = RootGrid.ActualTheme, Content = body,
            PrimaryButtonText = "Delete Locked Content", CloseButtonText = "Cancel", IsPrimaryButtonEnabled = false,
        };
        DialogButtonRoles.Apply(dialog, destructive: true);
        bool working = false;
        body.ConfirmationChanged += () => dialog.IsPrimaryButtonEnabled = body.IsConfirmed;
        body.CloseRequested += () => { if (!working) dialog.Hide(); };
        dialog.Closing += (_, args) => { if (working) args.Cancel = true; };
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            if (!body.IsConfirmed) { args.Cancel = true; return; }
            var deferral = args.GetDeferral(); working = true; body.SetWorking(true); body.SetError(null);
            try
            {
                if (File.Exists(PendingFileLockPath) || new RecoveryKeyMigration(Path.Combine(SecurityDirectory, "key-migration"), new AtomicFileDocumentStore()).IsPending)
                    throw new IOException("Finish the interrupted security update before deleting locked content.");
                if (!await FlushCurrentDocumentAsync("lostRecoveryKey") || !await FlushPresentationSettingsAsync()) throw new IOException("Save your changes before deleting locked content.");
                aiTurn?.Cancel(); await aiRunning; await RelockDrawingsAsync();
                var protection = LibraryBackupStore.ProtectionGate(libraryRootPath); await protection.WaitAsync();
                try
                {
                    await documentSaveGate.WaitAsync();
                    try
                    {
                        await SecurityLibrary.DeleteAfterLostKeyAsync(reviewed, fileHistoryStore, backups, reviewedBackups);
                        foreach (string account in new[] { "primary", "rotation-previous", "rotation-next" })
                            try { recoveryVault.Remove(recoveryVault.Retrieve(RecoveryVaultResource, account)); }
                            catch (System.Runtime.InteropServices.COMException error) when (error.HResult == unchecked((int)0x80070490)) { }
                        documentStore.RelockAll(); aiConversations.RelockAll(); unlockSession.End();
                        if (localCanvasSession.DocumentPath is { } path && !File.Exists(path))
                        {
                            if (ReferenceEquals(activeCanvasSession, localCanvasSession)) ResetCurrentDocumentState();
                            localCanvasSession.DocumentPath = null; localCanvasSession.DocumentBase = null; localCanvasSession.DiskVersion = null;
                            securityLockedDocumentPath = null;
                        }
                    }
                    finally { documentSaveGate.Release(); }
                }
                finally { protection.Release(); }
                LoadDefaultLibraryDocuments(); RefreshTrash();
                ViewModel.StatusText = "Locked content permanently deleted";
            }
            catch (Exception error)
            {
                args.Cancel = true; body.SetError(error.Message);
                try { reviewed = await SecurityLibrary.ListAsync(); reviewedBackups = await backups.EncryptedDrawingsAsync(); body.SetCount(reviewed.Count, reviewedBackups.Count); }
                catch (Exception refreshError) { body.SetCount(0); body.SetError(error.Message + " " + refreshError.Message); }
            }
            finally { working = false; body.SetWorking(false); deferral.Complete(); }
        };
        await dialog.ShowAsync();
    }
}
