using ExcalidrawZ.App.Views;
using ExcalidrawZ.App.ViewModels;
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
            if (!await ConfirmDestructiveActionAsync(ids.Count == 1 ? "Delete permanently?" : $"Delete {ids.Count} items permanently?", "These items and their history cannot be recovered.", "Delete permanently")) return;
            foreach (Guid id in ids)
            {
                var snapshots = libraryCatalog.HistoryContentIds(id);
                libraryCatalog.DeleteFromTrash(id); await fileHistoryStore.DeleteDetachedSnapshotsAsync(snapshots);
            }
        });
        trashPage.EmptyRequested += () => _ = RunTrashActionAsync("Empty Trash", async () =>
        {
            if (!await ConfirmDestructiveActionAsync("Are you sure you want to permanently erase the items in the Trash?", "All items in Recently Deleted will be permanently deleted, including their history.", "Empty Trash")) return;
            foreach (var item in libraryCatalog.TrashItems()) { var snapshots = libraryCatalog.HistoryContentIds(item.Id); libraryCatalog.DeleteFromTrash(item.Id); await fileHistoryStore.DeleteDetachedSnapshotsAsync(snapshots); }
        });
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
            string path = libraryCatalog.TrashContentPath(item.Id);
            return SidebarDocumentItem.FromPath(path, modifiedAt: item.Kind == ExcalidrawZ.Domain.Documents.LibraryItemKind.File ? File.GetLastWriteTimeUtc(path) : item.DeletedAt.UtcDateTime, displayName: item.Name);
        });
        UpdateTrashNavigationItem(entries.Count > 0);
        QueueMissingFileCovers();
        return entries.Count > 0;
    }
    private async Task ShowLibraryTrashAsync()
    {
        if (!await FlushCurrentDocumentAsync("openTrash") || !await FlushPresentationSettingsAsync()) return;
        if (RefreshTrash()) { MyFilesHeader.IsExpanded = true; ShowPage(MainPage.Trash); }
        else ShowPage(MainPage.Home);
    }
}
