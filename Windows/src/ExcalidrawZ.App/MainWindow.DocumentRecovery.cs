using System.Security.Cryptography;
using System.Text;
using ExcalidrawZ.Canvas.Synchronization;
using ExcalidrawZ.Domain.Documents;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private bool missingDrawingDialogOpen;

    private async Task<bool> RecoverMissingDrawingAsync(CanvasSession session, bool allowDiscard)
    {
        if (missingDrawingDialogOpen || session.Room is not null || RootGrid.XamlRoot is not { } root ||
            session.DocumentPath is not { } source || session.Sync.CaptureSaveTarget(source) is not { } target)
            return false;

        missingDrawingDialogOpen = true;
        try
        {
            ContentDialog dialog = new()
            {
                XamlRoot = root,
                RequestedTheme = RootGrid.ActualTheme,
                Title = AppText.Get("MissingDrawingTitle"),
                Content = AppText.Get("MissingDrawingRecoveryHelp"),
                PrimaryButtonText = AppText.Get("SaveCopyToMyFiles"),
                SecondaryButtonText = allowDiscard ? AppText.Get("DiscardDrawingChanges") : string.Empty,
                CloseButtonText = AppText.Get("Cancel"),
            };
            DialogButtonRoles.Apply(dialog);
            if (allowDiscard) dialog.SecondaryButtonStyle = (Style)Application.Current.Resources["DangerButtonStyle"];
            ContentDialogResult choice = await dialog.ShowAsync();
            if (isDisposed || !ReferenceEquals(activeCanvasSession, session) || !session.Sync.CanPersist(target)) return false;
            if (choice == ContentDialogResult.Secondary && allowDiscard)
            {
                ResetCurrentDocumentState();
                CanvasWebView.Opacity = 0;
                UpdateViewerBinding();
                return true;
            }
            if (choice != ContentDialogResult.Primary) return false;

            await SaveMissingDrawingCopyAsync(session, source);
            return !session.Sync.IsDirty || await SaveCanvasDocumentAsync(session);
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception exception)
        {
            if (!isDisposed) await ShowErrorDialogAsync(AppText.Get("MissingDrawingCopyFailed"), exception.Message);
            return false;
        }
        finally { missingDrawingDialogOpen = false; }
    }

    private async Task SaveMissingDrawingCopyAsync(CanvasSession session, string source)
    {
        CancellationToken token = securityAccessCancellation.Token;
        await documentSaveGate.WaitAsync(token);
        try
        {
            if (!ReferenceEquals(session, activeCanvasSession) || session.Sync.CaptureSaveTarget(source) is not { } target ||
                session.DocumentBase is not { } original)
                throw new OperationCanceledException();
            if (!libraryCatalog.IsInitialized) throw new IOException(AppText.Get("TheMyFilesCatalogIs_89998dd"));
            string? protectionId = session.DocumentProtectionId;
            if (protectionId is null && documentStore.IsKnownProtected(source))
                throw new IOException(AppText.Get("MissingDrawingProtectionUnavailable"));

            DocumentSnapshotPayload snapshot = await RequestDocumentSnapshotAsync(session, target);
            token.ThrowIfCancellationRequested();
            if (!session.Sync.CanPersist(target)) throw new OperationCanceledException();
            ExcalidrawDocument recovered = original.WithSceneSnapshot(
                ExcalidrawDocument.Parse(Encoding.UTF8.GetString(snapshot.Json)).Root);
            string originalName = Path.GetFileNameWithoutExtension(source);
            if (originalName.Length > 160) originalName = originalName[..160].TrimEnd();
            string fileName = AppText.Format("RecoveredDrawingName", originalName) + ".excalidraw";
            string destination = FindAvailableDestination(defaultGroupPath, fileName);
            byte[] bytes = Encoding.UTF8.GetBytes(recovered.ToJson(writeIndented: false));
            string version;
            try { version = await documentStore.WriteRecoveredCopyAsync(destination, bytes, protectionId, token); }
            finally { if (protectionId is not null) CryptographicOperations.ZeroMemory(bytes); }
            libraryCatalog.RegisterFile(destination);
            AddOrPromoteRecentDocument(destination);

            if (!ReferenceEquals(session, activeCanvasSession) || !session.Sync.CanPersist(target))
                throw new OperationCanceledException();
            session.Sync.MarkCommitted(target, snapshot.Revision);
            if (!session.Sync.TryRelocate(source, destination)) throw new OperationCanceledException();
            currentDocumentPath = destination;
            session.SetDocumentBaseline(recovered, version);
            ViewModel.DocumentName = Path.GetFileNameWithoutExtension(destination);
            ViewModel.IsDirty = session.Sync.IsDirty;
            ViewModel.StatusText = AppText.Get("SavedToMyFiles_74c1118");
            temporaryDocuments.Close(source);
            ViewModel.RemoveRecentDocument(source);
            ResetFileHistorySession();
            ResetPresentationSession();
            SetActiveGroup(defaultGroupPath);
            RefreshRecentDocumentNavigationItems();
            UpdateSidebarSelection();
            UpdateViewerBinding();
        }
        finally { documentSaveGate.Release(); }
    }
}
