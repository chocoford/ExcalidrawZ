using ExcalidrawZ.App.ViewModels;
using ExcalidrawZ.App.Views;
using ExcalidrawZ.Storage.Documents;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private readonly Dictionary<string, NavigationViewItem> linkedFolderNavigationItems = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IReadOnlyList<DrawingBrowserEntry>> linkedFolderEntries = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Task> linkedFolderLoads = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource linkedFolderReads = new();
    private long linkedFolderNavigationGeneration;

    private SidebarLinkedFolderItem? FindLinkedFolderRoot(string path) => LinkedStorageHeader.MenuItems
        .OfType<NavigationViewItem>().Select(item => item.DataContext).OfType<SidebarLinkedFolderItem>()
        .Where(folder => IsPathInside(path, folder.Path)).OrderByDescending(folder => folder.Path.Length).FirstOrDefault();

    private NavigationViewItem? FindLinkedFolderNavigationItem(string path) =>
        linkedFolderNavigationItems.GetValueOrDefault(Path.GetFullPath(path));

    private LibraryWorkspaceService GetWorkspaceForPath(string path)
    {
        if (libraryWorkspace.IsInLibrary(path)) return libraryWorkspace;
        SidebarLinkedFolderItem root = FindLinkedFolderRoot(path) ??
            throw new InvalidOperationException(AppText.Get("TheFolderIsNoLonger_6e7b76f"));
        if (!Directory.Exists(path)) throw new DirectoryNotFoundException("The local folder is unavailable.");
        return new LibraryWorkspaceService(root.Path);
    }

    private async Task OpenLinkedFolderAsync(string path, bool flushCanvas = true,
        PageTransitionDirection direction = PageTransitionDirection.Automatic, bool expandSidebarFolder = true,
        bool useIndexedContents = false)
    {
        if (isDisposed || isSavingDrawingDeparture || isApplyingCloudRefresh) return;
        string fullPath = Path.GetFullPath(path);
        long generation = ++linkedFolderNavigationGeneration;
        try
        {
            SidebarLinkedFolderItem root = FindLinkedFolderRoot(fullPath) ??
                throw new DirectoryNotFoundException("The folder is no longer linked.");
            if (flushCanvas && currentPage == MainPage.Canvas)
            {
                if (!await LeaveCanvasAsync())
                {
                    SelectActiveDocumentNavigationItem();
                    return;
                }
            }
            if (isDisposed || generation != linkedFolderNavigationGeneration) return;
            ViewModel.StatusText = AppText.Format("Opening_17e2087", Path.GetFileName(fullPath));
            bool canUseIndex = useIndexedContents && linkedFolderEntries.ContainsKey(fullPath) &&
                !unavailableLinkedFolders.ContainsKey(fullPath);
            bool isKnownCloudFolder = CloudSessionForPath(fullPath) is not null && FindLinkedFolderNavigationItem(fullPath) is not null;
            bool refreshAfterReturn = (canUseIndex || isKnownCloudFolder) && Directory.Exists(fullPath);
            if (!refreshAfterReturn)
            {
                Stack<string> ancestors = new();
                for (string? parent = Path.GetDirectoryName(fullPath);
                    parent is not null && IsPathInside(parent, root.Path);
                    parent = Path.GetDirectoryName(parent))
                {
                    if (!linkedFolderEntries.ContainsKey(parent)) ancestors.Push(parent);
                }
                while (ancestors.TryPop(out string? ancestor))
                {
                    await LoadLinkedFolderContentsAsync(ancestor);
                    if (isDisposed || generation != linkedFolderNavigationGeneration) return;
                }
                await LoadLinkedFolderContentsAsync(fullPath);
                if (isDisposed || generation != linkedFolderNavigationGeneration) return;
            }
            if (FindLinkedFolderRoot(fullPath) is null) return;
            if (CloudSessionForPath(fullPath) is { } cloud)
            {
                cloud.NextWorkspaceSync = DateTimeOffset.MinValue;
            }
            SetActiveGroup(fullPath);
            if (expandSidebarFolder && FindLinkedFolderNavigationItem(fullPath) is { } item) item.IsExpanded = true;
            await ShowFileReturnPageAsync(MainPage.FileHome, direction);
            if (isDisposed || currentPage != MainPage.FileHome || activeGroupPath != fullPath) return;
            ViewModel.StatusText = AppText.Format("Drawings_959acc6", Path.GetFileName(fullPath), ViewModel.GroupDocuments.Count);
            if (refreshAfterReturn)
            {
                // The folder monitor and availability UI already handle background refresh results.
                // Its IO does not need to finish before the indexed cards can appear.
                await LoadLinkedFolderContentsAsync(fullPath);
            }
        }
        catch (OperationCanceledException) when (isDisposed) { }
        catch (Exception exception)
        {
            if (isDisposed || generation != linkedFolderNavigationGeneration) return;
            SelectActiveDocumentNavigationItem();
            await ShowErrorDialogAsync(AppText.Get("CouldnTOpenTheLocal_650003b"), exception.Message);
        }
    }

    private Task LoadLinkedFolderContentsAsync(string path)
    {
        if (linkedFolderLoads.TryGetValue(path, out Task? pending)) return pending;
        TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        linkedFolderLoads.Add(path, completion.Task);
        _ = CompleteLinkedFolderReadAsync(path, completion);
        return completion.Task;
    }

    private async Task CompleteLinkedFolderReadAsync(string path, TaskCompletionSource completion)
    {
        try
        {
            await ReadLinkedFolderContentsAsync(path);
            completion.TrySetResult();
        }
        catch (OperationCanceledException exception) { completion.TrySetCanceled(exception.CancellationToken); }
        catch (Exception exception)
        {
            if (!isDisposed && FindLinkedFolderRoot(path) is not null)
            {
                unavailableLinkedFolders[path] = exception.Message;
                RefreshLinkedFolderAvailability();
            }
            completion.TrySetException(exception);
        }
        finally { linkedFolderLoads.Remove(path); }
    }

    private async Task ReadLinkedFolderContentsAsync(string path)
    {
        IReadOnlyList<DrawingBrowserEntry> entries = await DrawingFileBrowser.ReadFolderAsync(path, linkedFolderReads.Token);
        if (isDisposed || isClosingAfterFlush || FindLinkedFolderRoot(path) is null) return;
        entries = CombineCloudCatalog(path, entries);
        linkedFolderEntries.TryGetValue(path, out IReadOnlyList<DrawingBrowserEntry>? previous);
        bool wasUnavailable = unavailableLinkedFolders.Remove(path);
        if (previous?.SequenceEqual(entries) == true)
        {
            if (wasUnavailable) RefreshLinkedFolderAvailability();
            return;
        }
        linkedFolderEntries[path] = entries;
        HashSet<string> directories = entries.Where(entry => entry.IsDirectory).Select(entry => entry.Path)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (DrawingBrowserEntry removed in previous?.Where(entry => entry.IsDirectory && !directories.Contains(entry.Path)) ?? [])
            RemoveMissingLinkedFolderIndex(removed.Path);
        HashSet<string> files = entries.Where(entry => !entry.IsDirectory).Select(entry => entry.Path)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (SidebarDocumentItem missing in ViewModel.RecentDocuments.Where(document =>
            string.Equals(Path.GetDirectoryName(document.Path), path, StringComparison.OrdinalIgnoreCase) &&
            !files.Contains(document.Path)).ToArray()) ViewModel.RecentDocuments.Remove(missing);

        foreach (DrawingBrowserEntry entry in entries.Where(entry => !entry.IsDirectory))
        {
            SidebarDocumentItem? document = ViewModel.RecentDocuments.FirstOrDefault(document =>
                string.Equals(document.Path, entry.Path, StringComparison.OrdinalIgnoreCase));
            if (document is null)
                ViewModel.RecentDocuments.Add(SidebarDocumentItem.FromPath(entry.Path, GetDocumentDisplayLocation(entry.Path),
                    entry.ModifiedAt, isCloudPlaceholder: entry.IsCloudPlaceholder));
            else document.RefreshFromFolderScan(entry.ModifiedAt, entry.IsCloudPlaceholder);
        }
        RefreshLinkedFolderNavigationItems();
        if (string.Equals(path, activeGroupPath, StringComparison.OrdinalIgnoreCase)) SetActiveGroup(path);
        QueueMissingFileCovers();
        await SaveLinkedFolderCatalogAsync();
    }

    private void RefreshLinkedFolderNavigationItems()
    {
        UpdateLinkedFolderMonitors();
        foreach (string path in documentNavigationItems.Keys.Where(path => !libraryWorkspace.IsInLibrary(path)).ToArray())
            documentNavigationItems.Remove(path);
        linkedFolderNavigationItems.Clear();
        foreach (NavigationViewItem root in LinkedStorageHeader.MenuItems.OfType<NavigationViewItem>())
        {
            if (root.DataContext is SidebarLinkedFolderItem folder) PopulateLinkedFolderNavigationItem(root, folder);
        }
        RefreshLinkedFolderAvailability();
    }

    private void PopulateLinkedFolderNavigationItem(NavigationViewItem item, SidebarLinkedFolderItem folder)
    {
        bool wasExpanded = item.IsExpanded;
        Dictionary<string, NavigationViewItem> previousChildren = item.MenuItems.OfType<NavigationViewItem>()
            .Where(child => child.Tag is SidebarLinkedFolderItem)
            .ToDictionary(child => ((SidebarLinkedFolderItem)child.Tag).Path, StringComparer.OrdinalIgnoreCase);
        Dictionary<string, NavigationViewItem> previousDocuments = GetDocumentNavigationItems(item);
        linkedFolderNavigationItems[folder.Path] = item;
        if (!linkedFolderEntries.TryGetValue(folder.Path, out IReadOnlyList<DrawingBrowserEntry>? entries))
        {
            UpdateNavigationItems(item.MenuItems, []);
            item.HasUnrealizedChildren = true;
            return;
        }
        List<NavigationViewItem> children = [];
        foreach (DrawingBrowserEntry entry in entries.Where(entry => entry.IsDirectory))
        {
            SidebarLinkedFolderItem child = new(entry.Name, entry.Path);
            NavigationViewItem childItem = previousChildren.GetValueOrDefault(entry.Path) ?? CreateLinkedFolderNavigationItem(child);
            if (childItem.DataContext is SidebarLinkedFolderItem old && old != child)
            {
                childItem.DataContext = childItem.Tag = child;
                childItem.Content = child.DisplayName;
                childItem.ContextFlyout = CreateLinkedFolderContextFlyout(child);
                ToolTipService.SetToolTip(childItem, child.Path);
            }
            PopulateLinkedFolderNavigationItem(childItem, child);
            children.Add(childItem);
        }
        foreach (SidebarDocumentItem document in SortGroupDocuments(ViewModel.RecentDocuments.Where(document =>
            string.Equals(Path.GetDirectoryName(document.Path), folder.Path, StringComparison.OrdinalIgnoreCase))))
        {
            if (preferencesService.Preferences.FolderStructure == "tree") continue;
            NavigationViewItem documentItem = ReuseDocumentNavigationItem(document, previousDocuments);
            children.Add(documentItem);
            documentNavigationItems[document.Path] = documentItem;
        }
        UpdateNavigationItems(item.MenuItems, children);
        item.HasUnrealizedChildren = false;
        item.IsExpanded = wasExpanded;
    }

    private SidebarNavigationItem CreateLinkedFolderNavigationItem(SidebarLinkedFolderItem folder, bool isRoot = false)
    {
        SidebarNavigationItem item = new()
        {
            Content = folder.DisplayName, DataContext = folder, Tag = folder, HasUnrealizedChildren = true,
            Icon = new FontIcon { Glyph = "\uE8B7", FontSize = 14 },
            ContextFlyout = CreateLinkedFolderContextFlyout(folder, isRoot),
        };
        item.RowInvoked += SidebarNavigationItem_RowInvoked;
        ConfigureGroupNavigationDrop(item);
        if (isRoot) ConfigureFolderOrdering(item);
        ToolTipService.SetToolTip(item, folder.Path);
        return item;
    }

    private async void ShellNavigationView_Expanding(NavigationView sender, NavigationViewItemExpandingEventArgs args)
    {
        if (isDisposed || args.ExpandingItemContainer is not NavigationViewItem { DataContext: SidebarLinkedFolderItem folder } ||
            linkedFolderEntries.ContainsKey(folder.Path)) return;
        try { await LoadLinkedFolderContentsAsync(folder.Path); }
        catch (OperationCanceledException) when (isDisposed) { }
        catch (Exception exception) { if (!isDisposed) ViewModel.StatusText = AppText.Format("CouldnTRead_274dab7", folder.DisplayName, exception.Message); }
    }

    private async void RetryCloudFolder_Click(object sender, RoutedEventArgs args)
    {
        if (isTemporaryFileHome || CloudSessionForPath(activeGroupPath) is not { Running.IsCompleted: true } session) return;
        if (session.NeedsAuthorization)
        {
            FileHomeCloudRetryButton.Flyout?.Hide();
            await RunCloudActionAsync(() => ConnectCloudStorageAsync(session.Connection.Provider, session.Connection));
        }
        else
        {
            session.Running = SyncCloudSessionAsync(session);
            QueueCloudStatusRefresh();
        }
    }

    private async Task RemoveLinkedFolderAsync(SidebarLinkedFolderItem root)
    {
        NavigationViewItem? item = LinkedStorageHeader.MenuItems.OfType<NavigationViewItem>()
            .FirstOrDefault(item => item.DataContext is SidebarLinkedFolderItem folder &&
                string.Equals(folder.Path, root.Path, StringComparison.OrdinalIgnoreCase));
        if (item is null) return;
        ++linkedFolderNavigationGeneration;
        LinkedStorageHeader.MenuItems.Remove(item);
        foreach (string path in linkedFolderEntries.Keys.Where(path => IsPathInside(path, root.Path) && FindLinkedFolderRoot(path) is null).ToArray())
        {
            linkedFolderEntries.Remove(path);
            unavailableLinkedFolders.Remove(path);
        }
        unavailableLinkedFolders.Remove(root.Path);
        bool wasActive = IsPathInside(activeGroupPath, root.Path) && FindLinkedFolderRoot(activeGroupPath) is null;
        if (wasActive) SetActiveGroup(defaultGroupPath);
        RefreshRecentDocumentNavigationItems();
        UpdateLinkedStorageEmptyState();
        RefreshDocumentDisplayLocations();
        if (wasActive && currentPage == MainPage.FileHome) ShowPage(MainPage.FileHome);
        if (await SaveLinkedFolderCatalogAsync()) ViewModel.StatusText = AppText.Format("RemovedLinkedFolder_37512fc", root.DisplayName);
    }

    private void RemoveMissingLinkedFolderIndex(string missingPath)
    {
        bool IsRemoved(string path) => IsPathInside(path, missingPath) &&
            !(FindLinkedFolderRoot(path) is { } root && IsPathInside(root.Path, missingPath));
        foreach (string path in linkedFolderEntries.Keys.Where(IsRemoved).ToArray())
        {
            linkedFolderEntries.Remove(path);
            unavailableLinkedFolders.Remove(path);
        }
        foreach (SidebarDocumentItem document in ViewModel.RecentDocuments.Where(document =>
            !libraryWorkspace.IsInLibrary(document.Path) && IsRemoved(document.Path)).ToArray())
            ViewModel.RecentDocuments.Remove(document);
    }
}
