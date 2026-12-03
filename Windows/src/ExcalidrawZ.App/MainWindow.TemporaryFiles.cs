using ExcalidrawZ.App.ViewModels;
using ExcalidrawZ.Domain.Documents;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private readonly TemporaryDocumentWorkspace temporaryDocuments = new();
    private readonly Queue<string> externalFileRequests = new();
    private bool openingExternalFiles, isTemporaryFileHome, canvasStartupFailed;

    internal void OpenExternalFiles(IReadOnlyList<string> paths)
    {
        if (isDisposed || paths.Count == 0) return;
        if (canvasStartupFailed)
        {
            _ = ShowErrorDialogAsync("Couldn’t open the drawing", "The canvas could not start. Restart ExcalidrawZ and open the drawing again.");
            return;
        }
        foreach (string request in paths)
        {
            if (ExternalOpenTarget.Parse(request) is not { } target) continue;
            string path = target.Value;
            if (externalFileRequests.Contains(path, StringComparer.Ordinal)) continue;
            externalFileRequests.Enqueue(path);
            if (target.Kind == ExternalOpenKind.Drawing && IsUnlinkedExternalDocument(path))
            {
                temporaryDocuments.Register(path);
                AddOrPromoteRecentDocument(path);
            }
        }
        RefreshRecentDocumentNavigationItems();
        TemporaryFilesHeader.RefreshVisibility(reveal: true);
        _ = OpenQueuedExternalFilesAsync();
    }

    private async Task OpenQueuedExternalFilesAsync()
    {
        if (openingExternalFiles || externalFileRequests.Count == 0 || !RootGrid.IsLoaded || !localCanvasSession.IsReady || isDisposed) return;
        openingExternalFiles = true;
        try
        {
            while (externalFileRequests.TryDequeue(out string? path) && !isDisposed)
            {
                try { await OpenExternalTargetAsync(path); }
                catch (Exception exception)
                {
                    CancelFileOpenTransition(activeFileOpenTransition);
                    if (currentDocumentPath is null)
                    {
                        if (ExternalOpenTarget.Parse(path)?.Kind == ExternalOpenKind.Drawing && temporaryDocuments.Contains(path)) ShowTemporaryFileHome();
                        else ShowPage(MainPage.Home);
                    }
                    await ShowErrorDialogAsync("Couldn’t open the item", exception.Message);
                }
            }
        }
        finally { openingExternalFiles = false; }
    }

    private bool IsUnlinkedExternalDocument(string path) => !libraryCatalog.Contains(path) && FindLinkedFolderRoot(path) is null;

    private void RefreshTemporaryNavigationItems()
    {
        foreach (string path in temporaryDocuments.Paths.Where(path => !IsUnlinkedExternalDocument(path)).ToArray())
        {
            temporaryDocuments.Close(path);
            var document = ViewModel.RecentDocuments.FirstOrDefault(document => document.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
            document?.SetDisplayLocation(GetDocumentDisplayLocation(path));
        }
        var existing = GetDocumentNavigationItems(TemporaryFilesHeader);
        var rows = temporaryDocuments.Paths.Select(path => ViewModel.RecentDocuments.FirstOrDefault(document => document.Path.Equals(path, StringComparison.OrdinalIgnoreCase)))
            .OfType<SidebarDocumentItem>().Select(document =>
            {
                var row = ReuseDocumentNavigationItem(document, existing);
                documentNavigationItems[document.Path] = row; return row;
            }).ToArray();
        UpdateNavigationItems(TemporaryFilesHeader.MenuItems, rows);
        TemporaryFilesHeader.RefreshVisibility();
        TemporaryFilesHeader.ContextFlyout = CreateTemporaryGroupMenu();
    }

    private void ShowTemporaryFileHome(PageTransitionDirection direction = PageTransitionDirection.Automatic)
    {
        isTemporaryFileHome = true;
        UpdateTemporaryFileHome();
        ShowPage(MainPage.FileHome, direction);
    }

    private void UpdateTemporaryFileHome()
    {
        FileHomeTitleText.Text = "Temporary";
        FileHomeCommandBar.Visibility = Visibility.Collapsed;
        TemporaryFileHomeCommandBar.Visibility = Visibility.Visible;
        FileHomeCloudRetryButton.Visibility = Visibility.Collapsed;
        ViewModel.GroupFolders.Clear();
        ViewModel.SetGroupDocuments(ViewModel.RecentDocuments.Where(document => temporaryDocuments.Contains(document.Path)));
        UpdateEmptyStates(); QueueCloudStatusRefresh();
    }

    private MenuFlyout CreateTemporaryGroupMenu()
    {
        MenuFlyout menu = new();
        menu.Items.Add(TemporaryMenuAction("Open file…", "\uE8A7", PickAndOpenDocumentAsync));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(TemporaryMenuAction("Close all", "\uE711", () => CloseTemporaryDocumentsAsync(temporaryDocuments.Paths.ToArray())));
        return menu;
    }

    private MenuFlyout CreateTemporaryDocumentMenu(SidebarDocumentItem document)
    {
        MenuFlyout menu = new();
        menu.Items.Add(TemporaryMenuAction("Open", "\uE8A7", () => OpenDocumentFromItemAsync(document)));
        menu.Items.Add(TemporaryMenuAction("Save to My Files", "\uE8B7", () => SaveTemporaryDocumentToLibraryAsync(document)));
        menu.Items.Add(MenuItem("Show in File Explorer", "\uE8B7", () => RevealInFileExplorer(document.Path)));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(TemporaryMenuAction("Close", "\uE711", () => CloseTemporaryDocumentsAsync([document.Path])));
        return menu;
    }

    private MenuFlyoutItem TemporaryMenuAction(string text, string glyph, Func<Task> action) => MenuItem(text, glyph, async () =>
    {
        try { await action(); }
        catch (Exception exception) when (!isDisposed) { await ShowErrorDialogAsync(text, exception.Message); }
    });

    private async Task SaveTemporaryDocumentToLibraryAsync(SidebarDocumentItem document)
    {
        if (!await FlushCurrentDocumentAsync("saveTemporaryToLibrary") || !await FlushPresentationSettingsAsync()) return;
        var paths = await libraryWorkspace.ImportAsync([document.Path], defaultGroupPath);
        string destination = paths.Single();
        await presentationStore.CopyAsync(document.Path, destination);
        bool wasVisible = currentPage == MainPage.Canvas && string.Equals(currentDocumentPath, document.Path, StringComparison.OrdinalIgnoreCase);
        bool wasTemporaryHome = isTemporaryFileHome && currentPage == MainPage.FileHome;
        if (!await CloseTemporaryDocumentsAsync([document.Path])) return;
        AddOrPromoteRecentDocument(destination);
        if (wasVisible || wasTemporaryHome) SetActiveGroup(defaultGroupPath);
        RefreshRecentDocumentNavigationItems();
        if (wasVisible) await OpenDocumentAsync(destination);
        else if (wasTemporaryHome) ShowPage(MainPage.FileHome);
    }

    private async Task<bool> CloseTemporaryDocumentsAsync(IReadOnlyList<string> paths)
    {
        await documentTransitionGate.WaitAsync();
        try
        {
            bool closesRetained = currentDocumentPath is { } retained && paths.Contains(retained, StringComparer.OrdinalIgnoreCase);
            bool closesVisible = closesRetained && currentPage == MainPage.Canvas;
            bool closesLoading = currentDocumentPath is null && externalFileRequests.TryPeek(out string? opening) && paths.Contains(opening, StringComparer.OrdinalIgnoreCase);
            if (closesRetained && (!await FlushCurrentDocumentAsync("closeTemporary") || !await FlushPresentationSettingsAsync())) return false;
            if (closesRetained) ResetCurrentDocumentState();
            if (closesLoading) CancelFileOpenTransition(activeFileOpenTransition);
            string[] pending = externalFileRequests.Where(path => !paths.Contains(path, StringComparer.OrdinalIgnoreCase)).ToArray();
            externalFileRequests.Clear();
            foreach (string path in pending) externalFileRequests.Enqueue(path);
            foreach (string path in paths)
            {
                if (!temporaryDocuments.Close(path)) continue;
                ViewModel.RemoveRecentDocument(path);
                if (generatedTemporaryDrawings.Remove(path))
                {
                    try { File.Delete(path); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { System.Diagnostics.Debug.WriteLine(error.Message); }
                }
            }
            RefreshRecentDocumentNavigationItems();
            if (closesVisible || closesLoading || isTemporaryFileHome && currentPage == MainPage.FileHome)
            {
                if (temporaryDocuments.Paths.Count > 0) ShowTemporaryFileHome();
                else { isTemporaryFileHome = false; ShowPage(MainPage.Home); }
            }
            return true;
        }
        finally { documentTransitionGate.Release(); }
    }

    private async void CloseAllTemporaryFiles_Click(object sender, RoutedEventArgs args) =>
        await RunMenuActionAsync("Close temporary files", () => CloseTemporaryDocumentsAsync(temporaryDocuments.Paths.ToArray()));
}
