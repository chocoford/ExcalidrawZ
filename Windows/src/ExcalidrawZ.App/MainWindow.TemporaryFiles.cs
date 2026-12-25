using ExcalidrawZ.App.ViewModels;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Storage.Presentation;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private readonly TemporaryDocumentWorkspace temporaryDocuments = new();
    private readonly Queue<ExternalOpenTarget> externalFileRequests = new();
    private ExternalOpenTarget? openingExternalTarget;
    private string? startupExternalDrawingPath;
    private bool isTemporaryFileHome, canvasStartupFailed;

    internal void OpenExternalFiles(IReadOnlyList<string> paths)
    {
        if (isDisposed || paths.Count == 0) return;
        if (canvasStartupFailed)
        {
            _ = ShowErrorDialogAsync(AppText.Get("CouldnTOpenTheDrawing_6505004"), AppText.Get("TheCanvasCouldNotStart_ef35950"));
            return;
        }
        foreach (string request in paths)
        {
            if (ExternalOpenTarget.Parse(request) is not { } target) continue;
            string path = target.Value;
            if (openingExternalTarget?.HasSameDestination(target) == true ||
                externalFileRequests.Any(target.HasSameDestination)) continue;
            externalFileRequests.Enqueue(target);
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
        if (openingExternalTarget is not null || !RootGrid.IsLoaded || !localCanvasSession.IsReady || isDisposed) return;
        while (!isDisposed && externalFileRequests.TryDequeue(out var target))
        {
            openingExternalTarget = target;
            try { await OpenExternalTargetAsync(target); }
            catch (Exception exception)
            {
                ClearUnusedExternalStartupCover(target);
                if (!isDisposed)
                    await ShowErrorDialogAsync(AppText.Get("CouldnTOpenTheItem_603fe49"), exception.Message);
            }
            finally
            {
                ClearUnusedExternalStartupCover(target);
                openingExternalTarget = null;
            }
        }
    }

    private void ClearUnusedExternalStartupCover(ExternalOpenTarget target)
    {
        if (target.Kind != ExternalOpenKind.Drawing || !string.Equals(startupExternalDrawingPath, target.Value, StringComparison.OrdinalIgnoreCase)) return;
        startupExternalDrawingPath = null;
        if (isDisposed || currentPage != MainPage.Canvas || activeFileOpenTransition is not null ||
            currentDocumentPath is not null || currentCollaborationRoom is not null) return;
        CancelFileOpenTransition(null);
        if (temporaryDocuments.Contains(target.Value)) ShowTemporaryFileHome();
        else ShowPage(MainPage.Home);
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

    private void ShowTemporaryFileHome()
    {
        PrepareTemporaryFileHome();
        ShowPage(MainPage.FileHome);
    }

    private void PrepareTemporaryFileHome()
    {
        if (!isTemporaryFileHome) FileHomeDocumentsGrid.SelectedItems.Clear();
        isTemporaryFileHome = true;
        UpdateTemporaryFileHome();
    }

    private void UpdateTemporaryFileHome()
    {
        UpdateFileHomeBreadcrumb();
        TemporaryFileHomeMoreButton.Visibility = Visibility.Visible;
        TemporaryFileHomeCommandBar.Visibility = Visibility.Visible;
        FileHomeCloudRetryButton.Visibility = Visibility.Collapsed;
        UpdateDrawingCreationVisibility();
        ViewModel.GroupFolders.Clear();
        ViewModel.SetGroupDocuments(ViewModel.RecentDocuments.Where(document => temporaryDocuments.Contains(document.Path)));
        UpdateEmptyStates(); QueueCloudStatusRefresh();
    }

    private MenuFlyout CreateTemporaryGroupMenu(bool includeOpen = true)
    {
        MenuFlyout menu = new();
        if (includeOpen)
        {
            menu.Items.Add(TemporaryMenuAction(AppText.Get("OpenFile_0527d4d"), "\uE8A7", PickAndOpenDocumentAsync));
            menu.Items.Add(new MenuFlyoutSeparator());
        }
        menu.Items.Add(TemporaryMenuAction(AppText.Get("CloseAll_5d1552a"), "\uE711", () => CloseTemporaryDocumentsAsync(temporaryDocuments.Paths.ToArray())));
        return menu;
    }

    private MenuFlyout CreateTemporaryDocumentMenu(SidebarDocumentItem document)
    {
        MenuFlyout menu = new();
        menu.Items.Add(TemporaryMenuAction(AppText.Get("Open_ed077f3"), "\uE8A7", () => OpenDocumentFromItemAsync(document)));
        menu.Items.Add(TemporaryMenuAction(AppText.Get(ShowsMyFiles ? "SaveToMyFiles_8a42ecf" : "MoveTo_beb8194"), "\uE8B7",
            () => SaveTemporaryDocumentToLibraryAsync(document)));
        menu.Items.Add(MenuItem(AppText.Get("ShowInFileExplorer_b390c3c"), "\uE8B7", () => RevealInFileExplorer(document.Path)));
        menu.Items.Add(CreateAutomationFileAccessMenu(document));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(TemporaryMenuAction(AppText.Get("Close"), "\uE711", () => CloseTemporaryDocumentsAsync([document.Path])));
        return menu;
    }

    private MenuFlyoutItem TemporaryMenuAction(string text, string glyph, Func<Task> action) => MenuItem(text, glyph, async () =>
    {
        try { await action(); }
        catch (Exception exception) when (!isDisposed) { await ShowErrorDialogAsync(text, exception.Message); }
    });

    private async Task SaveTemporaryDocumentToLibraryAsync(SidebarDocumentItem document)
    {
        if (isDisposed) return;
        string source = document.Path;
        string? folder = ShowsMyFiles ? defaultGroupPath : await PickLinkedDrawingDestinationAsync();
        if (folder is null || !IsDrawingVisible(folder)) return;
        string? destinationToOpen = null;
        var token = securityAccessCancellation.Token;
        await documentTransitionGate.WaitAsync(token);
        try
        {
            if (isDisposed || !temporaryDocuments.Contains(source)) return;
            var session = activeCanvasSession;
            bool retained = string.Equals(session.DocumentPath, source, StringComparison.OrdinalIgnoreCase);
            long openIntent = documentOpenIntentGeneration;
            if ((retained && !await FlushCurrentDocumentAsync()) || !await FlushPresentationSettingsAsync()) return;
            token.ThrowIfCancellationRequested();

            var revision = session.Sync.CaptureSaveTarget(source);
            string? diskVersion = session.DiskVersion;
            string presentationKey = PresentationConfigurationStore.FileKey(source);
            var presentation = editedPresentationConfigurations.GetValueOrDefault(presentationKey);
            string destination = (await GetWorkspaceForPath(folder).ImportAsync([source], folder, token)).Single();
            if (isDisposed) return;
            AddOrPromoteRecentDocument(destination);
            if (!libraryWorkspace.IsInLibrary(destination))
            {
                await RefreshLinkedDocumentFolderAsync(destination);
            }
            try { await presentationStore.CopyAsync(source, destination, token); }
            finally { if (!isDisposed) RefreshRecentDocumentNavigationItems(); }
            if (isDisposed) return;

            // The copied bytes may precede edits received by WebView while the copy was written.
            // Keep that editor and its newer state open rather than switching to the copy.
            bool drawingChanged = retained && (documentOpenIntentGeneration != openIntent || session.Sync.IsDirty ||
                session.DiskVersion != diskVersion || session.Sync.CaptureSaveTarget(source) != revision);
            bool presentationChanged = !ReferenceEquals(editedPresentationConfigurations.GetValueOrDefault(presentationKey), presentation);
            if (drawingChanged || presentationChanged)
            {
                ViewModel.StatusText = AppText.Get(libraryWorkspace.IsInLibrary(destination) ? "SavedToMyFiles_74c1118" : "Saved");
                return;
            }

            bool wasVisible = retained && currentPage == MainPage.Canvas;
            bool wasTemporaryHome = isTemporaryFileHome && currentPage == MainPage.FileHome;
            RemoveTemporaryDocuments([source]);
            if (wasVisible) destinationToOpen = destination;
            else if (wasTemporaryHome && temporaryDocuments.Paths.Count == 0)
            {
                SetActiveGroup(folder);
                ShowPage(MainPage.FileHome);
            }
        }
        finally { documentTransitionGate.Release(); }
        if (destinationToOpen is not null) await OpenDocumentAsync(destinationToOpen);
    }

    private async Task CloseTemporaryDocumentsAsync(IReadOnlyList<string> paths)
    {
        await documentTransitionGate.WaitAsync();
        try
        {
            if (isDisposed) return;
            bool closesRetained = currentDocumentPath is { } retained && paths.Contains(retained, StringComparer.OrdinalIgnoreCase);
            if (closesRetained)
            {
                if (!await PrepareCanvasExitAsync()) return;
                do
                {
                    if (!await FlushCurrentDocumentAsync() || !await FlushPresentationSettingsAsync() || isDisposed) return;
                }
                while (documentSyncSession.IsDirty);
            }
            RemoveTemporaryDocuments(paths);
        }
        finally { documentTransitionGate.Release(); }
    }

    private void RemoveTemporaryDocuments(IReadOnlyList<string> paths)
    {
        bool closesRetained = currentDocumentPath is { } retained && paths.Contains(retained, StringComparer.OrdinalIgnoreCase);
        bool closesVisible = closesRetained && currentPage == MainPage.Canvas;
        bool closesLoading = currentDocumentPath is null && startupExternalDrawingPath is { } opening && paths.Contains(opening, StringComparer.OrdinalIgnoreCase);
        if (closesRetained) ResetCurrentDocumentState();
        if (closesLoading)
        {
            startupExternalDrawingPath = null;
            documentOpenIntentGeneration++;
            CancelFileOpenTransition(activeFileOpenTransition);
        }
        var pending = externalFileRequests.Where(target => target.Kind != ExternalOpenKind.Drawing ||
            !paths.Contains(target.Value, StringComparer.OrdinalIgnoreCase)).ToArray();
        externalFileRequests.Clear();
        foreach (var target in pending) externalFileRequests.Enqueue(target);
        foreach (string path in paths)
        {
            if (!temporaryDocuments.Close(path)) continue;
            ViewModel.RemoveRecentDocument(path);
            DeleteGeneratedTemporaryDrawing(path);
        }
        RefreshRecentDocumentNavigationItems();
        if (closesVisible || closesLoading || isTemporaryFileHome && currentPage == MainPage.FileHome)
        {
            if (temporaryDocuments.Paths.Count > 0) ShowTemporaryFileHome();
            else { isTemporaryFileHome = false; ShowPage(MainPage.Home); }
        }
    }

    private async void CloseAllTemporaryFiles_Click(object sender, RoutedEventArgs args) =>
        await RunMenuActionAsync(AppText.Get("CloseTemporaryFiles_6585dc2"), () => CloseTemporaryDocumentsAsync(temporaryDocuments.Paths.ToArray()));
}
