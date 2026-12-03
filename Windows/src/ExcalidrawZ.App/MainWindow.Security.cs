using System.Text;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Storage.Documents;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Security.Credentials;
using Windows.Security.Credentials.UI;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private const string RecoveryVaultResource = "ExcalidrawZ.LockedContent.RecoveryKey";
    private readonly PasswordVault recoveryVault = new();
    private Views.SecuritySettingsView? securitySettingsPage;

    private string? SavedRecoveryKey()
    {
        try { var credential = recoveryVault.Retrieve(RecoveryVaultResource, "primary"); credential.RetrievePassword(); return credential.Password; }
        catch (System.Runtime.InteropServices.COMException) { return null; }
    }

    private void SaveRecoveryKey(string key) => recoveryVault.Add(new PasswordCredential(RecoveryVaultResource, "primary", key));

    private async Task<DocumentFileContent> ReadProtectedDrawingAsync(string path)
    {
        try { return await documentStore.ReadAsync(path); }
        catch (LockedDocumentException)
        {
            if (!await RequestDrawingUnlockAsync(path, "Unlock this drawing to continue.")) throw new OperationCanceledException("The drawing remains locked.");
            return await documentStore.ReadAsync(path);
        }
    }

    private async Task<bool> RequestDrawingUnlockAsync(string path, string description, XamlRoot? xamlRoot = null, nint? authenticationOwner = null, bool useRecoveryKey = false, CancellationToken token = default)
    {
        long generation = unlockGeneration;
        using CancellationTokenSource operation = CancellationTokenSource.CreateLinkedTokenSource(token, securityAccessCancellation.Token);
        return await RequestRecoveryKeyAsync(useRecoveryKey ? "Use Recovery Key" : "Unlock drawing", description, allowSaved: !useRecoveryKey, xamlRoot: xamlRoot, authenticationOwner: authenticationOwner, validate: async key =>
        {
            await UnlockDrawingWithKeyAsync(path, key, generation, operation.Token);
        }) is not null;
    }

    private async Task<string?> RequestRecoveryKeyAsync(string title, string description, Func<string, Task> validate, bool allowSaved = true, XamlRoot? xamlRoot = null, Func<Task>? deleteLockedFile = null, nint? authenticationOwner = null)
    {
        long generation = unlockGeneration;
        using CancellationTokenSource operation = CancellationTokenSource.CreateLinkedTokenSource(securityAccessCancellation.Token);
        CancellationToken token = operation.Token;
        var availability = await SystemUnlockAvailabilityAsync();
        Views.ContentUnlockView body = new(title, description, allowSaved && availability.Available, recoveryOnly: !allowSaved,
            fallbackReason: allowSaved ? availability.Fallback : null);
        ContentDialog dialog = body.CreateDialog(xamlRoot ?? RootGrid.XamlRoot, RootGrid.ActualTheme);
        bool working = false, deleteRequested = false;
        string? answer = null;
        ContentUnlockFlow flow = new(() => unlockSession.RecoveryKey, ct => AuthenticateRecoveryKeyAsync(authenticationOwner, ct), async (key, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            if (generation != unlockGeneration || systemSessionLocked || isDisposed) throw new OperationCanceledException();
            await validate(key);
            ct.ThrowIfCancellationRequested();
            if (generation != unlockGeneration || systemSessionLocked || isDisposed) throw new OperationCanceledException();
            unlockSession.ActivateRecoveryKey(key);
        });
        void ShowFailure(Exception error)
        {
            if (error is SystemUnlockUnavailableException) body.SetSystemUnavailable(error.Message);
            else if (error is not OperationCanceledException)
            {
                string message = error is System.Security.Cryptography.CryptographicException
                    ? body.UsesRecoveryKey ? "The Recovery Key is incorrect or this content is damaged." : "The key saved on this device could not unlock this content. Use Recovery Key to try its original key."
                    : error.Message;
                body.SetError(message, deleteLockedFile is not null && error is System.Security.Cryptography.CryptographicException or InvalidDataException);
            }
        }
        if (allowSaved)
        {
            body.SetWorking(true);
            try { answer = await flow.TryAutomaticAsync(availability.Available, token); }
            catch (OperationCanceledException) { return null; }
            catch (Exception error) { ShowFailure(error); }
            finally { body.SetWorking(false); }
            if (answer is not null) return generation == unlockGeneration && !systemSessionLocked ? answer : null;
        }
        if (token.IsCancellationRequested || isDisposed) return null;
        body.CloseRequested += () => { if (!working) dialog.Hide(); };
        body.DeleteRequested += () => { if (!working) { deleteRequested = true; dialog.Hide(); } };
        dialog.Opened += (_, _) => { if (body.UsesRecoveryKey) body.ShowRecoveryKey(focus: true); };
        dialog.Closing += (_, args) => { if (working) args.Cancel = true; };
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            if (working || !body.CanUnlock) { args.Cancel = true; return; }
            bool manual = body.UsesRecoveryKey;
            var deferral = args.GetDeferral(); working = true; body.SetWorking(true); body.SetError(null);
            try
            {
                answer = manual ? await flow.UnlockWithRecoveryKeyAsync(body.RecoveryKey, token) : await flow.UnlockWithSystemAsync(token);
                args.Cancel = answer is null;
            }
            catch (Exception error) { args.Cancel = true; ShowFailure(error); }
            finally { working = false; body.SetWorking(false); deferral.Complete(); if (token.IsCancellationRequested) dialog.Hide(); }
        };
        await dialog.ShowAsync(); body.ClearKey();
        if (deleteRequested && deleteLockedFile is not null && await ConfirmDestructiveActionAsync("Delete this locked file permanently?", "This file and its history cannot be recovered.", "Delete permanently")) await deleteLockedFile();
        return generation == unlockGeneration && !systemSessionLocked && !token.IsCancellationRequested ? answer : null;
    }
    private async Task<string?> EnsureRecoveryKeyAsync()
    {
        if (SavedRecoveryKey() is { } existing) return existing;
        return await CreateRecoveryKeyAsync();
    }

    private async Task<string?> CreateRecoveryKeyAsync(bool save = true, int? resettingFileCount = null, Func<string, Task>? apply = null)
    {
        string key = LockedContentEnvelope.GenerateRecoveryKey();
        Views.RecoveryKeySetupView body = new(key, resettingFileCount);
        ContentDialog dialog = body.CreateDialog(RootGrid.XamlRoot, RootGrid.ActualTheme);
        bool working = false, savingFile = false;
        void UpdateBusyState()
        {
            body.SetWorking(working || savingFile);
            dialog.IsPrimaryButtonEnabled = body.IsConfirmed && !working && !savingFile;
        }
        body.CloseRequested += () => { if (!working && !savingFile) dialog.Hide(); };
        body.ConfirmationChanged += UpdateBusyState;
        body.CopyRequested += () =>
        {
            try { Windows.ApplicationModel.DataTransfer.DataPackage data = new(); data.SetText(key); Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data); body.SetCopied(); }
            catch (Exception error) { body.SetError(error.Message); }
        };
        body.SaveRequested += async () =>
        {
            if (working || savingFile) return;
            savingFile = true; UpdateBusyState(); body.SetError(null);
            try { if (await RecoveryKeyExport.SaveAsync(WinRT.Interop.WindowNative.GetWindowHandle(this), key)) body.SetSaved(); }
            catch (Exception error) { body.SetError(error.Message); }
            finally { savingFile = false; UpdateBusyState(); }
        };
        dialog.Closing += (_, args) => { if (working || savingFile) args.Cancel = true; };
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            if (!body.IsConfirmed || working || savingFile) { args.Cancel = true; return; }
            var deferral = args.GetDeferral(); working = true; UpdateBusyState(); body.SetError(null);
            try { if (apply is not null) await apply(key); }
            catch (Exception error) { args.Cancel = true; body.SetError(error.Message); }
            finally { working = false; UpdateBusyState(); deferral.Complete(); }
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return null;
        if (save) { SaveRecoveryKey(key); unlockSession.ActivateRecoveryKey(key); } return key;
    }

    private async Task LockDrawingAsync(string path)
    {
        if (!libraryWorkspace.IsInLibrary(path)) throw new InvalidOperationException("Move the drawing into My Files before locking it.");
        if (!await FlushCurrentDocumentAsync("lockFile")) return;
        if (!await FlushPresentationSettingsAsync()) return;
        if (IsProtectedDrawing(path))
        {
            await RelockDrawingsAsync(); ViewModel.StatusText = "Drawing locked"; return;
        }
        string? key = await EnsureRecoveryKeyAsync(); if (key is null) return;
        aiTurn?.Cancel(); await aiRunning;
        RootGrid.IsHitTestVisible = false;
        var protection = LibraryBackupStore.ProtectionGate(libraryRootPath); await protection.WaitAsync();
        await documentSaveGate.WaitAsync();
        try
        {
            var job = new PendingFileLock(Path.GetFullPath(path), Guid.NewGuid().ToString());
            if (File.Exists(PendingFileLockPath)) job = System.Text.Json.JsonSerializer.Deserialize<PendingFileLock>(await File.ReadAllTextAsync(PendingFileLockPath)) ?? throw new IOException("The pending lock operation is damaged.");
            await new AtomicFileDocumentStore().WriteAsync(PendingFileLockPath, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(job));
            await CompletePendingFileLockAsync(job, key);
        }
        finally { documentSaveGate.Release(); protection.Release(); RootGrid.IsHitTestVisible = !File.Exists(PendingFileLockPath); }
        if (aiOrigins.Contains(path)) { NewAiConversation(); await RefreshAiHistoryAsync(); }
        editedPresentationConfigurations.Remove(ExcalidrawZ.Storage.Presentation.PresentationConfigurationStore.FileKey(path));
        await RelockDrawingsAsync();
        ViewModel.StatusText = "Drawing locked";
    }

    private Task RelockDrawingsAsync() { CoverRevokedSession(); return RelockContentAsync(automatic: false); }

}
