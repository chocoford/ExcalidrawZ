using ExcalidrawZ.App.ViewModels;
using ExcalidrawZ.App.Views;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Storage.Documents;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private readonly LibraryTrashView trashPage = new() { Visibility = Visibility.Collapsed };
    private readonly Border trashDrawingInputGuard = new()
    {
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), Visibility = Visibility.Collapsed,
    };
    private readonly Dictionary<Guid, NavigationViewItem> trashNavigationRows = [];
    private LibraryTrashCard? CurrentDeletedDrawing => activeCanvasSession?.DeletedDrawing;
    private string? PresentedDrawingPath => activeCanvasSession?.PresentedPath;
    private bool trashActionRunning;

    private LibraryTrashCard? TrashCardForPath(string path) =>
        trashPage.Cards.FirstOrDefault(card => card.HasRetainedContent && card.Item.Kind == LibraryItemKind.File &&
            string.Equals(card.Document.Path, path, StringComparison.OrdinalIgnoreCase));

    private void InitializeLibraryTrash()
    {
        // NavigationView has not attached its content to the visual tree yet.
        PagesHost.Children.Add(trashPage);
        CanvasWorkspace.Children.Insert(CanvasWorkspace.Children.IndexOf(FileOpenTransitionLayer), trashDrawingInputGuard);
        trashDrawingInputGuard.Tapped += (_, args) =>
        {
            args.Handled = RequestRecoveryForCanvasDrawing();
        };
        trashPage.OpenRequested += (id, container) => _ = RunMenuActionAsync(AppText.Get("RecentlyDeleted"),
            () => OpenTrashDrawingAsync(id, FindFileCardCover(container)));
        trashPage.RecoverRequested += ids => _ = RecoverTrashItemsAsync(ids);
        trashPage.DeleteRequested += ids => _ = PermanentlyDeleteTrashItemsAsync(ids);
        trashPage.EmptyRequested += () => _ = EmptyLibraryTrashAsync();
        MenuFlyout sidebarMenu = new();
        var empty = MenuItem(AppText.Get("EmptyTrash_b85cf08"), "\uE74D", async () => await EmptyLibraryTrashAsync());
        empty.Foreground = (Brush)Application.Current.Resources["SystemFillColorCriticalBrush"];
        sidebarMenu.Items.Add(empty);
        TrashNavigationItem.ContextFlyout = sidebarMenu;
    }

    private Task EmptyLibraryTrashAsync() => RunTrashActionAsync(AppText.Get("EmptyTrash_b85cf08"), async () =>
    {
        if (!await ConfirmDestructiveActionAsync(AppText.Get("AreYouSureYouWant_87864e4"), AppText.Get("AllItemsInRecentlyDeleted_bf6c0a5"), AppText.Get("EmptyTrash_b85cf08"))) return;
        DeleteTrashItems(libraryCatalog.TrashItems().Select(item => item.Id));
    });

    private Task OpenTrashDrawingAsync(Guid entryId, FrameworkElement? transitionSource = null)
    {
        if (isDisposed || trashActionRunning || !ShowsMyFiles ||
            trashPage.Cards.FirstOrDefault(card => card.Item.Id == entryId && card.Item.Kind == LibraryItemKind.File &&
                card.HasRetainedContent && !card.Item.IsPurging) is not { } drawing) return Task.CompletedTask;
        return OpenDocumentFromItemAsync(drawing.Document, transitionSource, deletedDrawing: drawing);
    }

    private void UpdateTrashDrawingInputGuard()
    {
        bool readOnly = currentPage == MainPage.Canvas && CurrentDeletedDrawing is not null;
        trashDrawingInputGuard.Visibility = readOnly && securityLockedDocumentPath is null ? Visibility.Visible : Visibility.Collapsed;
        if (!readOnly) return;
        CanvasWebView.IsHitTestVisible = false;
        CanvasWebView.IsTabStop = false;
    }

    private bool RequestRecoveryForCanvasDrawing()
    {
        if (currentPage != MainPage.Canvas || CurrentDeletedDrawing is not { } drawing) return false;
        if (activeFileOpenTransition is null && pendingDocumentLoad is null && securityLockedDocumentPath is null)
            _ = RecoverTrashItemsAsync([drawing.Item.Id], confirm: true);
        return true;
    }

    private Task RecoverTrashItemsAsync(IReadOnlyList<Guid> ids, bool confirm = false) =>
        RunTrashActionAsync(AppText.Get("Recover_0c5327f"), async () =>
        {
            if (confirm && !await ConfirmTrashDrawingRecoveryAsync()) return;
            string? activeDrawing = null;
            ApplyToTrashItems(ids, id =>
            {
                string restored = libraryCatalog.RestoreFromTrash(id);
                if (currentPage == MainPage.Canvas && CurrentDeletedDrawing?.Item.Id == id) activeDrawing = restored;
            });
            if (activeDrawing is not null && !isDisposed) await OpenDocumentAsync(activeDrawing);
        });

    private async Task<bool> ConfirmTrashDrawingRecoveryAsync()
    {
        ContentDialog dialog = new()
        {
            XamlRoot = RootGrid.XamlRoot, RequestedTheme = RootGrid.ActualTheme,
            Title = AppText.Get("TrashDrawingRecoverTitle"), Content = AppText.Get("TrashDrawingRecoverMessage"),
            PrimaryButtonText = AppText.Get("Recover_0c5327f"), CloseButtonText = AppText.Get("Cancel"),
        };
        DialogButtonRoles.Apply(dialog);
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private Task PermanentlyDeleteTrashItemsAsync(IReadOnlyList<Guid> ids) =>
        RunTrashActionAsync(AppText.Get("DeletePermanently_280b10c"), async () =>
        {
            if (await ConfirmDestructiveActionAsync(
                ids.Count == 1 ? AppText.Get("DeletePermanently_c1b15a3") : AppText.Format("DeleteItemsPermanently_e5fe5a0", ids.Count),
                AppText.Get("TheseItemsAndTheirHistory_c27d149"), AppText.Get("DeletePermanently_280b10c")))
                DeleteTrashItems(ids);
        });

    private static void ApplyToTrashItems(IEnumerable<Guid> ids, Action<Guid> action)
    {
        List<string> errors = [];
        foreach (Guid id in ids)
        {
            try { action(id); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
            { errors.Add(error.Message); }
        }
        if (errors.Count != 0) throw new IOException(string.Join(Environment.NewLine, errors));
    }

    private void DeleteTrashItems(IEnumerable<Guid> ids)
    {
        try { ApplyToTrashItems(ids, libraryCatalog.DeleteFromTrash); }
        finally { QueueTrashHistoryCleanup(); }
    }

    private void QueueTrashHistoryCleanup()
    {
        if (!isDisposed) TrackHistoryTask(ResumeTrashHistoryCleanupAsync());
    }

    private async Task ResumeTrashHistoryCleanupAsync()
    {
        try { await fileHistoryStore.FinishTrashHistoryCleanupAsync(); }
        catch (Exception exception)
        {
            if (!isDisposed) ViewModel.StatusText = $"{AppText.Get("FileDeletedHistoryCouldNot_709b175")} {exception.Message}";
        }
    }
    private async Task RunTrashActionAsync(string name, Func<Task> action)
    {
        if (trashActionRunning) return;
        trashActionRunning = true; trashPage.SetBusy(true);
        try
        {
            await RunMenuActionAsync(name, async () =>
            {
                try { await action(); }
                catch (Exception error) when (!isDisposed && (error is IOException or UnauthorizedAccessException or InvalidOperationException))
                {
                    await ShowErrorDialogAsync(name, error.Message);
                }
                finally
                {
                    if (!isDisposed) LoadDefaultLibraryDocuments();
                }
            });
        }
        finally { trashActionRunning = false; trashPage.SetBusy(false); }
    }
    private MenuFlyout CreateTrashDocumentMenu(LibraryTrashItem item)
    {
        MenuFlyout menu = new();
        var recover = MenuItem(AppText.Get("Recover_0c5327f"), "\uE7A7", () => RecoverTrashItemsAsync([item.Id]));
        recover.IsEnabled = !item.IsPurging;
        menu.Items.Add(recover);
        var delete = MenuItem(AppText.Get("DeletePermanently_280b10c"), "\uE74D", () => PermanentlyDeleteTrashItemsAsync([item.Id]));
        delete.Foreground = (Brush)Application.Current.Resources["SystemFillColorCriticalBrush"];
        menu.Items.Add(delete);
        return menu;
    }

    private bool RefreshTrash()
    {
        var entries = libraryCatalog.IsInitialized ? libraryCatalog.TrashItems() : [];
        bool cardsChanged = trashPage.SetItems(entries, item =>
        {
            try
            {
                string path = libraryCatalog.TrashContentPath(item.Id);
                return SidebarDocumentItem.FromPath(path,
                    modifiedAt: item.Kind == LibraryItemKind.File ? File.GetLastWriteTimeUtc(path) : item.DeletedAt.UtcDateTime,
                    displayName: item.Name);
            }
            catch (FileNotFoundException) { return null; }
        }, preferencesService.Preferences.FileSortField);

        List<NavigationViewItem> rows = [];
        Dictionary<Guid, NavigationViewItem> previous = new(trashNavigationRows);
        trashNavigationRows.Clear();
        if (preferencesService.Preferences.FolderStructure != "tree")
        {
            foreach (var card in trashPage.Cards.Where(card => card.Item.Kind == LibraryItemKind.File))
            {
                if (!previous.TryGetValue(card.Item.Id, out var row) || !ReferenceEquals(row.Tag, card))
                    row = CreateDocumentNavigationItem(card.Document, card);
                trashNavigationRows.Add(card.Item.Id, row);
                rows.Add(row);
            }
        }
        UpdateNavigationItems(TrashNavigationItem.MenuItems, rows);
        bool hasItems = entries.Count > 0;
        TrashNavigationItem.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;
        if (!hasItems && currentPage == MainPage.Trash) ShowPage(MainPage.Home);
        if (!hasItems && currentPage == MainPage.Settings && settingsReturnPage == MainPage.Trash) settingsReturnPage = MainPage.Home;
        if (startupDocumentPath is { } startup && IsPathInside(startup, libraryCatalog.TrashPath) && TrashCardForPath(startup) is null)
        {
            startupDocumentPath = null;
            CancelFileOpenTransition(activeFileOpenTransition, restoreCanvas: false);
            if (currentPage == MainPage.Canvas) ShowPage(hasItems ? MainPage.Trash : MainPage.Home);
        }
        if (CurrentDeletedDrawing is { } active && !entries.Any(item => item.Id == active.Item.Id && !item.IsPurging))
        {
            MainPage destination = hasItems ? MainPage.Trash : MainPage.Home;
            ResetCurrentDocumentState();
            CompleteSecurityOpen();
            CancelFileOpenTransition(activeFileOpenTransition, restoreCanvas: false);
            if (currentPage == MainPage.Canvas) ShowPage(destination, PageTransitionDirection.Backward);
            if (currentPage == MainPage.Settings && settingsReturnPage == MainPage.Canvas) settingsReturnPage = destination;
        }
        if (hasItems && cardsChanged) QueueMissingFileCovers();
        return hasItems;
    }
    private async Task ShowLibraryTrashAsync()
    {
        if (currentPage == MainPage.Canvas && !await LeaveCanvasAsync()) return;
        if (!ShowsMyFiles || isDisposed) return;
        bool hasTrash = RefreshTrash();
        if (hasTrash) MyFilesHeader.IsExpanded = true;
        await ShowFileReturnPageAsync(hasTrash ? MainPage.Trash : MainPage.Home);
    }
}
