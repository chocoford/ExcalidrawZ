using ExcalidrawZ.App.ViewModels;
using ExcalidrawZ.App.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private void RefreshRecentDocumentNavigationItems()
    {
        ClearSidebarDragState();
        StopSidebarReorderAnimations();
        Dictionary<string, NavigationViewItem> existingGroups = new(groupNavigationItems, StringComparer.OrdinalIgnoreCase);
        groupNavigationItems.Clear();
        documentNavigationItems.Clear();
        ILookup<string, SidebarDocumentItem>? documentsByFolder = preferencesService.Preferences.FolderStructure == "tree"
            ? null
            : ViewModel.RecentDocuments.ToLookup(
                document => Path.GetDirectoryName(document.Path) ?? string.Empty, StringComparer.OrdinalIgnoreCase);
        NavigationViewItem[] groups = (libraryCatalog.IsInitialized ? LibraryGroupPaths(libraryRootPath) : [])
            .Select(CreateSidebarGroup)
            .OrderBy(group => group.IsDefault ? 0 : 1)
            .ThenBy(FolderOrderRank)
            .ThenBy(group => Path.GetFileName(group.Path), StringComparer.CurrentCultureIgnoreCase)
            .Select(group => CreateGroupNavigationItem(group, existingGroups, documentsByFolder)).ToArray();
        UpdateNavigationItems(MyFilesHeader.MenuItems, [.. groups, TrashNavigationItem]);
        RefreshTrash();

        if (groupNavigationItems.Count == 0) MyFilesHeader.IsExpanded = false;
        RefreshLinkedFolderNavigationItems();
        RefreshTemporaryNavigationItems();
        if (isTemporaryFileHome) UpdateTemporaryFileHome();
        else SetActiveGroup(activeGroupPath);
        UpdateSidebarSelection();
    }

    private NavigationViewItem CreateGroupNavigationItem(
        SidebarGroupItem group,
        Dictionary<string, NavigationViewItem> existingGroups,
        ILookup<string, SidebarDocumentItem>? documentsByFolder)
    {
        if (!existingGroups.TryGetValue(group.Path, out NavigationViewItem? item) && group.LibraryId is { } id)
            item = existingGroups.Values.FirstOrDefault(row => row.DataContext is SidebarGroupItem previous && previous.LibraryId == id);
        if (item is null)
        {
            SidebarNavigationItem groupItem = new()
            {
                Content = group.DisplayName,
                DataContext = group,
                Tag = group,
                IsExpanded = IsPathInside(activeGroupPath, group.Path),
                Icon = new FontIcon { FontSize = 14, Glyph = "\uE8B7" },
            };
            groupItem.RowInvoked += SidebarNavigationItem_RowInvoked;
            ConfigureFolderOrdering(groupItem);
            item = groupItem;
            ConfigureGroupNavigationDrop(item);
        }
        item.Content = group.DisplayName;
        item.DataContext = group;
        item.Tag = group;
        item.ContextFlyout = CreateGroupContextFlyout(group);
        groupNavigationItems[group.Path] = item;
        List<NavigationViewItem> children = LibraryGroupPaths(group.Path)
            .Select(CreateSidebarGroup)
            .OrderBy(FolderOrderRank)
            .ThenBy(child => Path.GetFileName(child.Path), StringComparer.CurrentCultureIgnoreCase)
            .Select(child => CreateGroupNavigationItem(child, existingGroups, documentsByFolder)).ToList();
        if (documentsByFolder is not null)
        {
            Dictionary<string, NavigationViewItem> existingDocuments = GetDocumentNavigationItems(item);
            foreach (SidebarDocumentItem document in SortGroupDocuments(documentsByFolder[group.Path]))
            {
                NavigationViewItem documentItem = ReuseDocumentNavigationItem(document, existingDocuments);
                children.Add(documentItem);
                documentNavigationItems[document.Path] = documentItem;
            }
        }

        UpdateNavigationItems(item.MenuItems, children);
        return item;
    }

    private static Dictionary<string, NavigationViewItem> GetDocumentNavigationItems(NavigationViewItem parent) =>
        parent.MenuItems.OfType<NavigationViewItem>()
            .Where(item => item.DataContext is SidebarDocumentItem)
            .ToDictionary(item => ((SidebarDocumentItem)item.DataContext).Path, StringComparer.OrdinalIgnoreCase);

    private void UpdateNavigationItems(IList<object> items, IReadOnlyList<NavigationViewItem> desired) =>
        SidebarNavigation.ReconcileItems(items, desired, ShellNavigationView.SelectedItem);

    private NavigationViewItem ReuseDocumentNavigationItem(
        SidebarDocumentItem document,
        Dictionary<string, NavigationViewItem> existingDocuments)
    {
        if (!existingDocuments.TryGetValue(document.Path, out NavigationViewItem? item))
            return CreateDocumentNavigationItem(document);
        if (!ReferenceEquals(item.DataContext, document) || item.Content is Grid surface && surface.Children.FirstOrDefault() is TextBlock text && text.Text != document.DisplayName)
            UpdateDocumentNavigationItem(item, document);
        else
        {
            ToolTipService.SetToolTip(item, document.DisplayLocation);
            // Move destinations may change while this row's drawing stays the same.
            item.ContextFlyout = CreateDocumentContextFlyout(document);
        }
        return item;
    }

    private void UpdateDocumentNavigationItem(NavigationViewItem item, SidebarDocumentItem document)
    {
        bool drawingChanged = !ReferenceEquals(item.DataContext, document);
        item.DataContext = document;
        item.Tag = document;
        if (item.Content is Grid surface && surface.Children.FirstOrDefault() is TextBlock label)
        {
            label.Text = document.DisplayName;
            if (surface.Children.OfType<ContentPresenter>().FirstOrDefault() is { } icon)
                icon.Content = SidebarDrawingIcon.Create(document);
            BindDocumentCloudStatus(surface, document);
        }
        if (drawingChanged && item.IsLoaded) _ = ProbeSidebarDrawingLockAsync(document);
        ToolTipService.SetToolTip(item, document.DisplayLocation);
        item.ContextFlyout = CreateDocumentContextFlyout(document);
    }

    private void RenameDocumentNavigationItem(string previousPath, string destination)
    {
        SidebarDocumentItem? document = ViewModel.RecentDocuments.FirstOrDefault(item =>
            string.Equals(item.Path, destination, StringComparison.OrdinalIgnoreCase));
        if (document is null || !documentNavigationItems.Remove(previousPath, out NavigationViewItem? item)) return;
        UpdateDocumentNavigationItem(item, document);
        documentNavigationItems[destination] = item;

        string? directory = Path.GetDirectoryName(destination);
        NavigationViewItem? parent = directory is null ? null :
            groupNavigationItems.GetValueOrDefault(directory) ?? FindLinkedFolderNavigationItem(directory);
        if (parent is null || !parent.MenuItems.Contains(item)) return;
        SidebarDocumentItem[] ordered = SortGroupDocuments(ViewModel.RecentDocuments.Where(candidate =>
            string.Equals(Path.GetDirectoryName(candidate.Path), directory, StringComparison.OrdinalIgnoreCase))).ToArray();
        int firstFile = parent.MenuItems.ToList().FindIndex(child =>
            child is NavigationViewItem { DataContext: SidebarDocumentItem });
        int fileIndex = Array.IndexOf(ordered, document);
        if (firstFile < 0 || fileIndex < 0) return;
        object? selected = ShellNavigationView.SelectedItem;
        SidebarNavigation.PlaceItem(parent.MenuItems, item, firstFile + fileIndex, selected);
        if (selected is not null && !ReferenceEquals(selected, ShellNavigationView.SelectedItem))
            ShellNavigationView.SelectedItem = selected;
    }

    private SidebarGroupItem CreateSidebarGroup(string groupPath)
    {
        string fullPath = Path.GetFullPath(groupPath);
        return new SidebarGroupItem(
            GetGroupDisplayName(fullPath),
            fullPath,
            string.Equals(fullPath, defaultGroupPath, StringComparison.OrdinalIgnoreCase),
            libraryCatalog.IsInitialized ? libraryCatalog.Find(fullPath)?.Id : null);
    }

    private NavigationViewItem CreateDocumentNavigationItem(SidebarDocumentItem document, LibraryTrashCard? deleted = null)
    {
        Grid dragSurface = new()
        {
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ColumnSpacing = 6,
            ColumnDefinitions =
            {
                new() { Width = GridLength.Auto },
                new() { Width = new GridLength(1, GridUnitType.Star) },
                new() { Width = GridLength.Auto },
            },
        };
        TextBlock label = new()
        {
            Text = document.DisplayName,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(label, 1);
        dragSurface.Children.Add(label);
        dragSurface.Children.Add(new ContentPresenter { Content = SidebarDrawingIcon.Create(document), VerticalAlignment = VerticalAlignment.Center });
        if (deleted is null) BindDocumentCloudStatus(dragSurface, document);
        NavigationViewItem item = new()
        {
            Content = dragSurface,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            DataContext = document,
            Tag = (object?)deleted ?? document,
        };
        void ProbeOnLoad(object sender, RoutedEventArgs args)
        {
            item.Loaded -= ProbeOnLoad;
            if (item.DataContext is SidebarDocumentItem loaded) _ = ProbeSidebarDrawingLockAsync(loaded);
        }
        item.Loaded += ProbeOnLoad;
        ToolTipService.SetToolTip(item, document.DisplayLocation);
        if (deleted is null)
        {
            item.ContextFlyout = CreateDocumentContextFlyout(document);
            ConfigureDocumentNavigationDrag(item, dragSurface);
        }
        else item.ContextFlyout = CreateTrashDocumentMenu(deleted.Item);
        return item;
    }

    private async Task RevealOpenedDocumentNavigationAsync(string path, long openGeneration)
    {
        long navigationGeneration = linkedFolderNavigationGeneration;
        bool IsCurrent() => !isDisposed && currentPage == MainPage.Canvas && currentCollaborationRoom is null &&
            openGeneration == documentOpenRequestGeneration && navigationGeneration == linkedFolderNavigationGeneration &&
            string.Equals(PresentedDrawingPath, path, StringComparison.OrdinalIgnoreCase);
        if (!IsCurrent()) return;

        if (CurrentDeletedDrawing is not null)
        {
            MyFilesHeader.IsExpanded = true;
            TrashNavigationItem.IsExpanded = true;
            SelectActiveDocumentNavigationItem(reveal: true);
            return;
        }
        if (temporaryDocuments.Contains(path)) isTemporaryFileHome = true;
        else SetActiveGroup(Path.GetDirectoryName(path) ?? defaultGroupPath);
        try
        {
            if (FindLinkedFolderRoot(path) is { } root)
            {
                Stack<string> ancestors = new();
                for (string? directory = Path.GetDirectoryName(path);
                    directory is not null && IsPathInside(directory, root.Path);
                    directory = Path.GetDirectoryName(directory)) ancestors.Push(directory);
                while (ancestors.TryPop(out string? directory))
                {
                    if (!IsCurrent() || FindLinkedFolderRoot(path) is null) return;
                    // A newly opened file may be in an unindexed branch, or its parent may
                    // have been created since the last scan. Read only that branch.
                    if (!linkedFolderEntries.ContainsKey(directory) ||
                        (ancestors.TryPeek(out string? child) && FindLinkedFolderNavigationItem(child) is null))
                        await LoadLinkedFolderContentsAsync(directory);
                }
            }
        }
        catch (OperationCanceledException) when (isDisposed) { return; }
        catch (Exception exception)
        {
            // The drawing is already usable. A sidebar read must not undo the open.
            if (IsCurrent()) ViewModel.StatusText = AppText.Format("CouldnTLocateTheDrawing_103126d", exception.Message);
        }
        if (IsCurrent()) SelectActiveDocumentNavigationItem(reveal: true);
    }

    // Keep the requested drawing selected while the editor still holds the previous drawing for saving.
    private string? SidebarCanvasDocumentPath =>
        activeFileOpenTransition is { } opening && opening.OpenGeneration == documentOpenRequestGeneration
            ? opening.FileId : startupDocumentPath ?? PresentedDrawingPath;

    private void SelectActiveDocumentNavigationItem(bool reveal = false)
    {
        if (currentPage != MainPage.Canvas || SidebarCanvasDocumentPath is not { } path) return;
        NavigationViewItem? item = TrashCardForPath(path) is { } deleted
            ? trashNavigationRows.GetValueOrDefault(deleted.Item.Id) ?? TrashNavigationItem
            : documentNavigationItems.GetValueOrDefault(path);
        // The folders-only sidebar deliberately omits file rows; highlight the containing folder.
        if (reveal && item is null && Path.GetDirectoryName(path) is { } parent)
            item = groupNavigationItems.GetValueOrDefault(parent) ?? FindLinkedFolderNavigationItem(parent);
        if (item is null) return;
        if (reveal) SidebarNavigation.Reveal(ShellNavigationView, item);
        else ShellNavigationView.SelectedItem = item;
    }
}
