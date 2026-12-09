using System.Text.Json;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.App.Views;
using ExcalidrawZ.Storage.Documents;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private static string LibraryBackupPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ExcalidrawZ", "backups");
    private readonly HashSet<string> administrationChangedDocuments = new(StringComparer.OrdinalIgnoreCase);
    private LibraryManagementView? libraryManagementPage;

    private void InitializeAdministrationSettings()
    {
        SettingsViewControl.CloudSyncRequested += async (_, _) => await RunMenuActionAsync(AppText.Get("CloudSync_b656469"), ShowCloudSyncSetupAsync);
        InitializeAiChat();
        SettingsViewControl.CreateManagementPage = category => category switch
        {
            "security" => CreateSecuritySettings(),
            "storage" => CreateCloudStorageSettings(),
            "ai" => CreateAiSettings(),
            "fonts" => CreateFontSettings(),
            _ => libraryManagementPage = new LibraryManagementView(category, libraryRootPath, LibraryBackupPath,
                WinRT.Interop.WindowNative.GetWindowHandle(this), preferencesService,
                async () => await FlushCurrentDocumentAsync() && await FlushPresentationSettingsAsync(), async path =>
                {
                    LoadDefaultLibraryDocuments(); await OpenDocumentAsync(path);
                }, path => presentationStore.ExportEntryAsync(path), (path, entry) => presentationStore.ImportEntryAsync(path, entry),
                async (document, token) => await CreateCanvasDocumentPreviewAsync(document, GetEffectiveTheme(), true, 720, token), () =>
                {
                    if (currentDocumentPath is { } path && libraryWorkspace.IsInLibrary(path)) administrationChangedDocuments.Add(path);
                    return Task.CompletedTask;
                }, LinkedBackupSources()) { UnlockBackupPreview = UnlockBackupPreviewAsync },
        };
    }

    private async Task<byte[]?> UnlockBackupPreviewAsync(byte[] encrypted, bool? useRecoveryKey, CancellationToken token)
    {
        long generation = unlockGeneration;
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(token, securityAccessCancellation.Token);
        byte[]? clear = null;
        Task Validate(string key)
        {
            operation.Token.ThrowIfCancellationRequested();
            if (generation != unlockGeneration || systemSessionLocked) throw new OperationCanceledException();
            clear = LockedContentEnvelope.Decrypt(encrypted, key, "file");
            SaveRecoveryKey(key); unlockSession.ActivateRecoveryKey(key); return Task.CompletedTask;
        }
        try
        {
            if (useRecoveryKey is null)
            {
                if (unlockSession.RecoveryKey is not { } current) return null;
                try { await Validate(current); } catch (System.Security.Cryptography.CryptographicException) { return null; }
            }
            else if (useRecoveryKey == true)
                await RequestRecoveryKeyAsync(AppText.Get("UnlockBackupPreview_41731a6"), AppText.Get("EnterTheRecoveryKeyFor_4be5259"), Validate, allowSaved: false, cancellationToken: token);
            else
            {
                string? key = await AuthenticateRecoveryKeyAsync(null, operation.Token);
                if (key is null) return null;
                await Validate(key);
            }
            operation.Token.ThrowIfCancellationRequested();
            return clear;
        }
        catch { if (clear is not null) System.Security.Cryptography.CryptographicOperations.ZeroMemory(clear); throw; }
    }

    private async Task ApplyCanvasFontsAsync()
    {
        string fonts = JsonSerializer.Serialize(preferencesService.Preferences.AddedFonts);
        foreach (var session in CanvasSessions.Where(session => session.IsReady))
        {
            try
            {
                await session.View.CoreWebView2.ExecuteScriptAsync($"window.excalidrawZHelper?.setAvailableFonts?.({fonts});");
            }
            catch (Exception exception) { System.Diagnostics.Debug.WriteLine($"Could not apply canvas fonts: {exception.Message}"); }
        }
    }
}
