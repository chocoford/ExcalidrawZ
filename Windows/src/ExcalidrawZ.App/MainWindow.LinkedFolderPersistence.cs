using ExcalidrawZ.App.ViewModels;
using ExcalidrawZ.Storage.Documents;
using Microsoft.UI.Xaml.Controls;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private readonly LinkedFolderCatalogStore linkedFolderCatalogStore;
    private Task<bool> linkedFolderCatalogSaveTask = Task.FromResult(true);
    private readonly Dictionary<string, string> unavailableLinkedFolders = new(StringComparer.OrdinalIgnoreCase);
    private bool linkedFolderCatalogLoaded;
    private long linkedFolderCatalogVersion;
    private long savedLinkedFolderCatalogVersion;

    private bool HasPendingLinkedFolderSave => linkedFolderCatalogVersion != savedLinkedFolderCatalogVersion ||
        !linkedFolderCatalogSaveTask.IsCompleted;

    private void RestoreLinkedFolders()
    {
        LinkedFolderCatalog catalog;
        try
        {
            catalog = linkedFolderCatalogStore.Load();
            linkedFolderCatalogLoaded = true;
        }
        catch (Exception exception)
        {
            ViewModel.StatusText = AppText.Format("CouldnTRestoreLocalFolders_3869ff8", exception.Message);
            return;
        }

        foreach (LinkedFolderReference root in catalog.Roots) AddLinkedFolderNavigationItem(root.Name, root.Path);
        HashSet<string> knownFiles = ViewModel.RecentDocuments.Select(document => document.Path)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (LinkedFolderIndex folder in catalog.Folders)
        {
            linkedFolderEntries[folder.Path] = folder.Entries;
            foreach (DrawingBrowserEntry file in folder.Entries.Where(entry => !entry.IsDirectory))
            {
                if (knownFiles.Add(file.Path))
                    ViewModel.RecentDocuments.Add(SidebarDocumentItem.FromPath(file.Path,
                        GetDocumentDisplayLocation(file.Path), file.ModifiedAt, isCloudPlaceholder: file.IsCloudPlaceholder));
            }
        }
        RefreshLinkedFolderNavigationItems();
        UpdateEmptyStates();
    }

    private async Task RevalidateLinkedFoldersAsync()
    {
        string[] folders = LinkedStorageHeader.MenuItems.OfType<NavigationViewItem>()
            .Select(item => item.DataContext).OfType<SidebarLinkedFolderItem>().Select(root => root.Path)
            .Concat(linkedFolderEntries.Keys).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(path => path.Length).ToArray();
        foreach (string path in folders)
        {
            if (isDisposed || isClosingAfterFlush) return;
            SidebarLinkedFolderItem? root = FindLinkedFolderRoot(path);
            if (root is null || (!path.Equals(root.Path, StringComparison.OrdinalIgnoreCase) &&
                (!linkedFolderEntries.ContainsKey(path) || unavailableLinkedFolders.ContainsKey(root.Path)))) continue;
            try { await LoadLinkedFolderContentsAsync(path); }
            catch (OperationCanceledException) when (isDisposed) { return; }
            catch (Exception)
            {
                if (isDisposed) return;
                // The read marks this folder unavailable and retains its cached index.
            }
        }
    }

    private void RefreshLinkedFolderAvailability()
    {
        foreach ((string path, NavigationViewItem item) in linkedFolderNavigationItems)
        {
            if (item.DataContext is not SidebarLinkedFolderItem folder) continue;
            if (UpdateCloudFolderIndicator(item, folder)) continue;
            bool unavailable = unavailableLinkedFolders.TryGetValue(path, out string? reason);
            item.Content = unavailable ? AppText.Format("Unavailable_3cdfb51", folder.DisplayName) : folder.DisplayName;
            ToolTipService.SetToolTip(item, unavailable ? $"{path}\n{reason}" : path);
        }
    }

    private Task<bool> SaveLinkedFolderCatalogAsync()
    {
        if (!linkedFolderCatalogLoaded)
        {
            ViewModel.StatusText = AppText.Get("CouldnTSaveLocalFolders_8059b3d");
            return Task.FromResult(false);
        }
        LinkedFolderCatalog snapshot = new()
        {
            Roots = LinkedStorageHeader.MenuItems.OfType<NavigationViewItem>()
                .Select(item => item.DataContext).OfType<SidebarLinkedFolderItem>()
                .Select(root => new LinkedFolderReference(root.DisplayName, root.Path)).ToArray(),
            Folders = linkedFolderEntries.Select(pair => new LinkedFolderIndex(pair.Key, pair.Value)).ToArray(),
        };
        linkedFolderCatalogSaveTask = SaveLinkedFolderCatalogSnapshotAsync(linkedFolderCatalogSaveTask,
            snapshot, ++linkedFolderCatalogVersion);
        return linkedFolderCatalogSaveTask;
    }

    private async Task<bool> SaveLinkedFolderCatalogSnapshotAsync(Task<bool> previous, LinkedFolderCatalog snapshot, long version)
    {
        await previous;
        try
        {
            await linkedFolderCatalogStore.SaveAsync(snapshot);
            savedLinkedFolderCatalogVersion = version;
            return true;
        }
        catch (Exception exception)
        {
            if (!isDisposed) ViewModel.StatusText = AppText.Format("CouldnTSaveLocalFolders_f94ceeb", exception.Message);
            return false;
        }
    }

    private async Task<bool> FlushLinkedFolderCatalogAsync()
    {
        await linkedFolderCatalogSaveTask;
        return !HasPendingLinkedFolderSave || await SaveLinkedFolderCatalogAsync();
    }

    private async Task DisposeLinkedFolderPersistenceAsync()
    {
        await linkedFolderCatalogSaveTask.ConfigureAwait(false);
        linkedFolderCatalogStore.Dispose();
    }

    private async Task RefreshLinkedDocumentFolderAsync(string documentPath)
    {
        QueueCloudUpload(documentPath);
        string? parent = Path.GetDirectoryName(documentPath);
        if (parent is not null && FindLinkedFolderRoot(parent) is not null)
        {
            try
            {
                // An earlier scan may have started before the file operation finished.
                if (linkedFolderLoads.TryGetValue(parent, out Task? pending)) await pending;
                await LoadLinkedFolderContentsAsync(parent);
            }
            catch (OperationCanceledException) when (isDisposed) { }
            catch (Exception exception)
            {
                // The file operation has already succeeded; keep it usable even if indexing fails.
                if (!isDisposed) ViewModel.StatusText = AppText.Format("CouldnTRefreshTheLocal_ecb7e06", exception.Message);
            }
        }
    }
}
