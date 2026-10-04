using ExcalidrawZ.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private NavigationViewItem? sidebarDocumentDropTarget;
    private NavigationViewItem? sidebarDraggedDocumentItem;
    private bool isOpeningSidebarDocument;

    private void ConfigureGroupNavigationDrop(NavigationViewItem item)
    {
        item.AllowDrop = true;
        item.DragOver += GroupNavigationItem_DragOver;
        item.DragLeave += DocumentNavigationItem_DragLeave;
        item.Drop += GroupNavigationItem_Drop;
    }

    private void ConfigureDocumentNavigationDrag(
        NavigationViewItem item,
        FrameworkElement dragSurface)
    {
        dragSurface.Tag = item;
        dragSurface.CanDrag = true;
        dragSurface.Tapped += DocumentNavigationDragSurface_Tapped;
        dragSurface.DragStarting += DocumentNavigationItem_DragStarting;
        dragSurface.DropCompleted += DocumentNavigationItem_DropCompleted;
        item.AllowDrop = true;
        item.DragOver += DocumentNavigationItem_DragOver;
        item.DragLeave += DocumentNavigationItem_DragLeave;
        item.Drop += DocumentNavigationItem_Drop;
    }

    private async void DocumentNavigationDragSurface_Tapped(
        object sender,
        TappedRoutedEventArgs args)
    {
        if (sender is not FrameworkElement
            {
                Tag: NavigationViewItem
                {
                    DataContext: SidebarDocumentItem document,
                } item,
            })
        {
            return;
        }

        args.Handled = true;
        ShellNavigationView.SelectedItem = item;
        await OpenSidebarDocumentAsync(document);
    }

    private async Task OpenSidebarDocumentAsync(SidebarDocumentItem document)
    {
        if (isOpeningSidebarDocument)
        {
            return;
        }

        isOpeningSidebarDocument = true;
        try
        {
            await OpenDocumentAsync(document.Path);
        }
        catch (Exception exception)
        {
            ViewModel.StatusText = $"Open failed: {exception.Message}";
        }
        finally
        {
            isOpeningSidebarDocument = false;
        }
    }

    private void DocumentNavigationItem_DragStarting(
        UIElement sender,
        DragStartingEventArgs args)
    {
        if (sender is not FrameworkElement
            {
                Tag: NavigationViewItem
                {
                    DataContext: SidebarDocumentItem document,
                } item,
            } || !libraryWorkspace.IsInLibrary(document.Path))
        {
            args.Cancel = true;
            return;
        }

        sidebarDraggedDocumentItem = item;
        item.Opacity = 0.45;
        args.AllowedOperations = DataPackageOperation.Move;
        args.Data.Properties.Title = document.DisplayName;
        args.Data.SetText(Path.GetFullPath(document.Path));
    }

    private void DocumentNavigationItem_DragOver(object sender, DragEventArgs args)
    {
        if (sender is not NavigationViewItem
            {
                DataContext: SidebarDocumentItem target,
            } item || sidebarDraggedDocumentItem is null ||
            !libraryWorkspace.IsInLibrary(target.Path))
        {
            return;
        }

        args.AcceptedOperation = DataPackageOperation.Move;
        args.DragUIOverride.Caption = "Move and reorder";
        args.DragUIOverride.IsCaptionVisible = true;
        ShowSidebarDropIndicator(item, IsDropBefore(args, item));
        args.Handled = true;
    }

    private void DocumentNavigationItem_DragLeave(object sender, DragEventArgs args)
    {
        if (ReferenceEquals(sender, sidebarDocumentDropTarget))
        {
            ClearSidebarDropIndicator();
        }
    }

    private void GroupNavigationItem_DragOver(object sender, DragEventArgs args)
    {
        if (sender is not NavigationViewItem
            {
                DataContext: SidebarGroupItem group,
            } item || sidebarDraggedDocumentItem is null ||
            !libraryWorkspace.IsInLibrary(group.Path))
        {
            return;
        }

        args.AcceptedOperation = DataPackageOperation.Move;
        args.DragUIOverride.Caption = $"Move to {group.DisplayName}";
        args.DragUIOverride.IsCaptionVisible = true;
        ShowSidebarGroupDropIndicator(item);
        args.Handled = true;
    }

    private async void GroupNavigationItem_Drop(object sender, DragEventArgs args)
    {
        if (sender is not NavigationViewItem
            {
                DataContext: SidebarGroupItem group,
            } || !args.DataView.Contains(StandardDataFormats.Text))
        {
            ClearSidebarDragState();
            return;
        }

        args.AcceptedOperation = DataPackageOperation.Move;
        args.Handled = true;
        ClearSidebarDropIndicator();
        try
        {
            string sourcePath = await args.DataView.GetTextAsync();
            await MoveSidebarDocumentToGroupAsync(sourcePath, group);
        }
        catch (Exception exception)
        {
            await ShowErrorDialogAsync("Couldn’t move the file", exception.Message);
        }
        finally
        {
            ClearSidebarDragState();
        }
    }

    private async void DocumentNavigationItem_Drop(object sender, DragEventArgs args)
    {
        if (sender is not NavigationViewItem
            {
                DataContext: SidebarDocumentItem target,
            } item || !args.DataView.Contains(StandardDataFormats.Text))
        {
            ClearSidebarDragState();
            return;
        }

        bool insertBefore = IsDropBefore(args, item);
        args.AcceptedOperation = DataPackageOperation.Move;
        args.Handled = true;
        ClearSidebarDropIndicator();

        try
        {
            string sourcePath = await args.DataView.GetTextAsync();
            await ReorderSidebarDocumentAsync(sourcePath, target.Path, insertBefore);
        }
        catch (Exception exception)
        {
            await ShowErrorDialogAsync("Couldn’t reorder the file", exception.Message);
        }
        finally
        {
            ClearSidebarDragState();
        }
    }

    private void DocumentNavigationItem_DropCompleted(
        UIElement sender,
        DropCompletedEventArgs args)
    {
        ClearSidebarDragState();
    }

    private async Task ReorderSidebarDocumentAsync(
        string sourcePath,
        string targetPath,
        bool insertBefore)
    {
        string source = Path.GetFullPath(sourcePath);
        string target = Path.GetFullPath(targetPath);
        if (string.Equals(source, target, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        SidebarDocumentItem? sourceDocument = ViewModel.RecentDocuments.FirstOrDefault(
            document => string.Equals(document.Path, source, StringComparison.OrdinalIgnoreCase));
        SidebarDocumentItem? targetDocument = ViewModel.RecentDocuments.FirstOrDefault(
            document => string.Equals(document.Path, target, StringComparison.OrdinalIgnoreCase));
        string? sourceGroup = Path.GetDirectoryName(source);
        string? targetGroup = Path.GetDirectoryName(target);
        if (sourceDocument is null || targetDocument is null ||
            sourceGroup is null || targetGroup is null ||
            !libraryWorkspace.IsInLibrary(source) || !libraryWorkspace.IsInLibrary(target))
        {
            return;
        }

        List<string> sourceOrder = GetOrderedGroupPaths(sourceGroup);
        List<string> targetOrder = string.Equals(
            sourceGroup,
            targetGroup,
            StringComparison.OrdinalIgnoreCase)
            ? sourceOrder
            : GetOrderedGroupPaths(targetGroup);

        sourceOrder.RemoveAll(path => string.Equals(path, source, StringComparison.OrdinalIgnoreCase));
        int targetIndex = targetOrder.FindIndex(
            path => string.Equals(path, target, StringComparison.OrdinalIgnoreCase));
        if (targetIndex < 0)
        {
            return;
        }

        if (!ReferenceEquals(sourceOrder, targetOrder))
        {
            string? destination = await MoveDocumentAsync(
                sourceDocument,
                targetGroup,
                activateDestination: false,
                refreshNavigation: false,
                updateFileRank: false);
            if (destination is null)
            {
                return;
            }
            source = destination;
        }

        int insertionIndex = insertBefore ? targetIndex : targetIndex + 1;
        targetOrder.Insert(Math.Clamp(insertionIndex, 0, targetOrder.Count), source);
        SettingsViewControl.SetCustomFileOrders(
            ReferenceEquals(sourceOrder, targetOrder)
                ? new[] { (IReadOnlyList<string>)targetOrder }
                : new[]
                {
                    (IReadOnlyList<string>)sourceOrder,
                    (IReadOnlyList<string>)targetOrder,
                });

        RefreshRecentDocumentNavigationItems();
        if (groupNavigationItems.TryGetValue(targetGroup, out NavigationViewItem? targetGroupItem))
        {
            targetGroupItem.IsExpanded = true;
        }
        ViewModel.StatusText = "File order updated.";
    }

    private List<string> GetOrderedGroupPaths(string groupPath)
    {
        return SortGroupDocuments(ViewModel.RecentDocuments.Where(document => string.Equals(
                Path.GetDirectoryName(document.Path),
                groupPath,
                StringComparison.OrdinalIgnoreCase)))
            .Select(document => Path.GetFullPath(document.Path))
            .ToList();
    }

    private async Task MoveSidebarDocumentToGroupAsync(
        string sourcePath,
        SidebarGroupItem targetGroup)
    {
        string source = Path.GetFullPath(sourcePath);
        string? sourceGroup = Path.GetDirectoryName(source);
        if (sourceGroup is null || string.Equals(
            sourceGroup,
            targetGroup.Path,
            StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        SidebarDocumentItem? sourceDocument = ViewModel.RecentDocuments.FirstOrDefault(
            document => string.Equals(document.Path, source, StringComparison.OrdinalIgnoreCase));
        if (sourceDocument is null || !libraryWorkspace.IsInLibrary(source))
        {
            return;
        }

        List<string> sourceOrder = GetOrderedGroupPaths(sourceGroup);
        List<string> targetOrder = GetOrderedGroupPaths(targetGroup.Path);
        sourceOrder.RemoveAll(path => string.Equals(path, source, StringComparison.OrdinalIgnoreCase));
        string? destination = await MoveDocumentAsync(
            sourceDocument,
            targetGroup.Path,
            activateDestination: false,
            refreshNavigation: false,
            updateFileRank: false);
        if (destination is null)
        {
            return;
        }

        targetOrder.Add(destination);
        SettingsViewControl.SetCustomFileOrders(new[]
        {
            (IReadOnlyList<string>)sourceOrder,
            (IReadOnlyList<string>)targetOrder,
        });
        RefreshRecentDocumentNavigationItems();
        if (groupNavigationItems.TryGetValue(targetGroup.Path, out NavigationViewItem? targetGroupItem))
        {
            targetGroupItem.IsExpanded = true;
        }
        ViewModel.StatusText = $"Moved {sourceDocument.DisplayName} to {targetGroup.DisplayName}.";
    }

    private static bool IsDropBefore(DragEventArgs args, FrameworkElement target)
    {
        return args.GetPosition(target).Y < target.ActualHeight / 2;
    }

    private void ShowSidebarDropIndicator(NavigationViewItem target, bool before)
    {
        if (!ReferenceEquals(sidebarDocumentDropTarget, target))
        {
            ClearSidebarDropIndicator();
            sidebarDocumentDropTarget = target;
        }

        target.BorderBrush = new SolidColorBrush(
            systemSettings.GetColorValue(Windows.UI.ViewManagement.UIColorType.Accent));
        target.BorderThickness = before
            ? new Thickness(0, 2, 0, 0)
            : new Thickness(0, 0, 0, 2);
    }

    private void ShowSidebarGroupDropIndicator(NavigationViewItem target)
    {
        if (!ReferenceEquals(sidebarDocumentDropTarget, target))
        {
            ClearSidebarDropIndicator();
            sidebarDocumentDropTarget = target;
        }

        target.BorderBrush = new SolidColorBrush(
            systemSettings.GetColorValue(Windows.UI.ViewManagement.UIColorType.Accent));
        target.BorderThickness = new Thickness(2);
    }

    private void ClearSidebarDropIndicator()
    {
        if (sidebarDocumentDropTarget is not null)
        {
            sidebarDocumentDropTarget.BorderBrush = null;
            sidebarDocumentDropTarget.BorderThickness = new Thickness(0);
            sidebarDocumentDropTarget = null;
        }
    }

    private void ClearSidebarDragState()
    {
        ClearSidebarDropIndicator();
        if (sidebarDraggedDocumentItem is not null)
        {
            sidebarDraggedDocumentItem.Opacity = 1;
            sidebarDraggedDocumentItem = null;
        }
    }
}
