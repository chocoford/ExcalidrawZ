using ExcalidrawZ.App.Views;
using ExcalidrawZ.App.ViewModels;
using ExcalidrawZ.Domain.Documents;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private readonly LibraryTrashView trashPage = new() { Visibility = Visibility.Collapsed };
    private bool trashActionRunning;
    private void InitializeLibraryTrash()
    {
        // NavigationView has not attached its content to the visual tree yet.
        PagesHost.Children.Add(trashPage);
        trashPage.RecoverRequested += ids => _ = RunTrashActionAsync("Recover", () =>
        {
            foreach (Guid id in ids) libraryCatalog.RestoreFromTrash(id);
            return Task.CompletedTask;
        });
        trashPage.DeleteRequested += ids => _ = RunTrashActionAsync("Delete permanently", async () =>
        {
            if (!await ConfirmDestructiveActionAsync(ids.Count == 1 ? AppText.Get("DeletePermanently_c1b15a3") : AppText.Format("DeleteItemsPermanently_e5fe5a0", ids.Count), AppText.Get("TheseItemsAndTheirHistory_c27d149"), AppText.Get("DeletePermanently_280b10c"))) return;
            DeleteTrashItems(ids);
        });
        trashPage.EmptyRequested += () => _ = RunTrashActionAsync("Empty Trash", async () =>
        {
            if (!await ConfirmDestructiveActionAsync(AppText.Get("AreYouSureYouWant_87864e4"), AppText.Get("AllItemsInRecentlyDeleted_bf6c0a5"), AppText.Get("EmptyTrash_b85cf08"))) return;
            DeleteTrashItems(libraryCatalog.TrashItems().Select(item => item.Id));
        });
    }

    private void DeleteTrashItems(IEnumerable<Guid> ids)
    {
        try { foreach (Guid id in ids) libraryCatalog.DeleteFromTrash(id); }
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
                finally { LoadDefaultLibraryDocuments(); RefreshTrash(); }
            });
        }
        finally { trashActionRunning = false; trashPage.SetBusy(false); }
    }
    private void UpdateTrashNavigationItem(bool? containsItems = null)
    {
        bool hasItems = containsItems ?? (libraryCatalog.IsInitialized && libraryCatalog.TrashItems().Count > 0);
        TrashNavigationItem.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;
        if (!hasItems && currentPage == MainPage.Trash) ShowPage(MainPage.Home);
    }
    private bool RefreshTrash()
    {
        var entries = libraryCatalog.TrashItems();
        trashPage.SetItems(entries, item =>
        {
            try
            {
                string path = libraryCatalog.TrashContentPath(item.Id);
                return SidebarDocumentItem.FromPath(path,
                    modifiedAt: item.Kind == LibraryItemKind.File ? File.GetLastWriteTimeUtc(path) : item.DeletedAt.UtcDateTime,
                    displayName: item.Name);
            }
            catch (FileNotFoundException) { return null; }
        });
        UpdateTrashNavigationItem(entries.Count > 0);
        QueueMissingFileCovers();
        return entries.Count > 0;
    }
    private async Task ShowLibraryTrashAsync()
    {
        if (!await PrepareCanvasExitAsync() ||
            !await FlushCurrentDocumentAsync() || !await FlushPresentationSettingsAsync() || isDisposed) return;
        bool hasTrash = RefreshTrash();
        if (hasTrash) MyFilesHeader.IsExpanded = true;
        await ShowFileReturnPageAsync(hasTrash ? MainPage.Trash : MainPage.Home);
    }
}
