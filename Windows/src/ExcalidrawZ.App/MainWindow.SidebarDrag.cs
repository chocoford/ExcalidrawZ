using ExcalidrawZ.App.ViewModels;
using ExcalidrawZ.Domain.Documents;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private NavigationViewItem? sidebarDocumentDropTarget;
    private NavigationViewItem? sidebarDraggedDocumentItem;
    private SidebarFileReorderSession? sidebarReorderSession;
    private bool isCompletingSidebarDrop;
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
                },
            })
        {
            return;
        }

        args.Handled = true;
        if (sidebarDraggedDocumentItem is not null || isCompletingSidebarDrop) return;
        await OpenSidebarDocumentAsync(document);
    }

    private async Task OpenSidebarDocumentAsync(SidebarDocumentItem document)
    {
        if (isOpeningSidebarDocument || sidebarDraggedDocumentItem is not null || isCompletingSidebarDrop)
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
            ViewModel.StatusText = AppText.Format("OpenFailed_e86bd5f", exception.Message);
            await ShowErrorDialogAsync(AppText.Get("CouldnTOpenTheDrawing_6505004"), exception.Message);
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
            } || isCompletingSidebarDrop || isDisposed || !libraryWorkspace.IsInLibrary(document.Path))
        {
            args.Cancel = true;
            return;
        }

        string? groupPath = Path.GetDirectoryName(document.Path);
        if (groupPath is null || !groupNavigationItems.TryGetValue(groupPath, out NavigationViewItem? group))
        {
            args.Cancel = true;
            return;
        }
        ClearSidebarDragState();
        sidebarDraggedDocumentItem = item;
        sidebarReorderSession = new(group.MenuItems.OfType<NavigationViewItem>()
            .Select(row => row.DataContext).OfType<SidebarDocumentItem>().Select(file => file.Path).ToArray(), document.Path);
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

        PreviewSidebarDocumentDrop(item, args);
    }

    private void Sidebar_DragOver(object sender, DragEventArgs args)
    {
        if (sidebarDraggedDocumentItem is not null)
        {
            args.DragUIOverride.IsCaptionVisible = false;
            args.DragUIOverride.IsGlyphVisible = false;
        }
        if (FindSidebarDocumentDropTarget(args) is { } item) PreviewSidebarDocumentDrop(item, args);
    }

    private async void Sidebar_Drop(object sender, DragEventArgs args)
    {
        if (FindSidebarDocumentDropTarget(args) is { } item) await DropSidebarDocumentAsync(item, args);
    }

    private NavigationViewItem? FindSidebarDocumentDropTarget(DragEventArgs args)
    {
        if (sidebarDraggedDocumentItem is null || isCompletingSidebarDrop ||
            !ShellNavigationView.IsPaneOpen || !MyFilesHeader.IsExpanded) return null;
        Point pointer = args.GetPosition(ShellNavigationView);
        NavigationViewItem? closest = null;
        double closestDistance = double.MaxValue;
        foreach (NavigationViewItem item in documentNavigationItems.Values)
        {
            if (!IsSidebarDocumentRowVisible(item)) continue;
            Point top = item.TransformToVisual(ShellNavigationView).TransformPoint(new Point());
            if (pointer.X < top.X || pointer.X > top.X + item.ActualWidth) continue;
            double distance = Math.Max(top.Y - pointer.Y, pointer.Y - top.Y - item.ActualHeight);
            if (distance <= 6 && distance < closestDistance)
            {
                closest = item;
                closestDistance = distance;
            }
        }
        return closest;
    }

    private bool IsSidebarDocumentRowVisible(NavigationViewItem item)
    {
        if (!item.IsLoaded || item.ActualHeight <= 0 || item.DataContext is not SidebarDocumentItem document) return false;
        string? groupPath = Path.GetDirectoryName(document.Path);
        while (groupPath is not null && groupNavigationItems.TryGetValue(groupPath, out NavigationViewItem? group))
        {
            if (!group.IsExpanded) return false;
            groupPath = Path.GetDirectoryName(groupPath);
        }
        return true;
    }

    private void PreviewSidebarDocumentDrop(NavigationViewItem item, DragEventArgs args)
    {
        if (sidebarDraggedDocumentItem is null || isCompletingSidebarDrop ||
            item.DataContext is not SidebarDocumentItem target) return;

        Point top = item.TransformToVisual(ShellNavigationView).TransformPoint(new Point());
        double pointerY = args.GetPosition(ShellNavigationView).Y;
        SidebarFileDropPlacement placement = SidebarFileReorderSession.GetPlacement(pointerY - top.Y, item.ActualHeight);
        args.AcceptedOperation = DataPackageOperation.Move;
        args.DragUIOverride.IsCaptionVisible = false;
        args.DragUIOverride.IsGlyphVisible = false;
        args.Handled = true;

        if (sidebarReorderSession is { } session && string.Equals(
            Path.GetDirectoryName(session.SourcePath), Path.GetDirectoryName(target.Path), StringComparison.OrdinalIgnoreCase))
        {
            if (session.Preview(target.Path, placement, pointerY, top.Y, item.ActualHeight))
            {
                ClearSidebarDropIndicator();
                ApplySidebarDocumentOrder(Path.GetDirectoryName(session.SourcePath)!, session.Order);
            }
        }
        else
        {
            ShowSidebarDropIndicator(item, placement);
        }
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
        if (args.DataView.Contains(FileHomeDrawingDragFormat) && sender is NavigationViewItem item &&
            SidebarFolderDropPath(item) is { } path)
        {
            if (CanDropFileHomeSelection(path, args))
            {
                PreviewFileHomeDrop(args);
                ShowSidebarGroupDropIndicator(item);
            }
            else
            {
                ClearSidebarDropIndicator();
                args.AcceptedOperation = DataPackageOperation.None;
                args.Handled = true;
            }
            return;
        }

        if (FindSidebarDocumentDropTarget(args) is { } documentItem)
        {
            PreviewSidebarDocumentDrop(documentItem, args);
            return;
        }
        if (sender is not NavigationViewItem
            {
                DataContext: SidebarGroupItem group,
            } groupItem || sidebarDraggedDocumentItem is null || isCompletingSidebarDrop ||
            !libraryWorkspace.IsInLibrary(group.Path))
        {
            return;
        }

        args.AcceptedOperation = DataPackageOperation.Move;
        args.DragUIOverride.IsCaptionVisible = false;
        args.DragUIOverride.IsGlyphVisible = false;
        ShowSidebarGroupDropIndicator(groupItem);
        args.Handled = true;
    }

    private async void GroupNavigationItem_Drop(object sender, DragEventArgs args)
    {
        if (isCompletingSidebarDrop) return;
        if (sender is NavigationViewItem item && SidebarFolderDropPath(item) is { } path &&
            args.DataView.Contains(FileHomeDrawingDragFormat))
        {
            await DropFileHomeSelectionAsync(path, args);
            return;
        }

        if (FindSidebarDocumentDropTarget(args) is { } documentItem)
        {
            await DropSidebarDocumentAsync(documentItem, args);
            return;
        }
        if (sender is not NavigationViewItem
            {
                DataContext: SidebarGroupItem group,
            } || sidebarDraggedDocumentItem?.DataContext is not SidebarDocumentItem sourceDocument)
        {
            ClearSidebarDragState();
            return;
        }

        args.AcceptedOperation = DataPackageOperation.Move;
        args.Handled = true;
        isCompletingSidebarDrop = true;
        ClearSidebarDropIndicator();
        try
        {
            CancelSidebarReorderPreview();
            await MoveSidebarDocumentToGroupAsync(sourceDocument.Path, group);
        }
        catch (Exception exception)
        {
            await ShowErrorDialogAsync(AppText.Get("CouldnTMoveTheFile_08aed8e"), exception.Message);
        }
        finally
        {
            ClearSidebarDragState();
        }
    }

    private static string? SidebarFolderDropPath(NavigationViewItem item) => item.DataContext switch
    {
        SidebarGroupItem group => group.Path,
        SidebarLinkedFolderItem folder => folder.Path,
        _ => null,
    };

    private async void DocumentNavigationItem_Drop(object sender, DragEventArgs args)
    {
        if (sender is NavigationViewItem item) await DropSidebarDocumentAsync(item, args);
    }

    private async Task DropSidebarDocumentAsync(NavigationViewItem item, DragEventArgs args)
    {
        if (item.DataContext is not SidebarDocumentItem target ||
            sidebarDraggedDocumentItem?.DataContext is not SidebarDocumentItem sourceDocument ||
            isCompletingSidebarDrop)
        {
            return;
        }

        SidebarFileDropPlacement placement = SidebarFileReorderSession.GetPlacement(
            args.GetPosition(item).Y, item.ActualHeight);
        PreviewSidebarDocumentDrop(item, args);
        args.AcceptedOperation = DataPackageOperation.Move;
        args.Handled = true;
        isCompletingSidebarDrop = true;
        ClearSidebarDropIndicator();

        try
        {
            if (sidebarReorderSession is { } session && string.Equals(
                Path.GetDirectoryName(session.SourcePath), Path.GetDirectoryName(target.Path), StringComparison.OrdinalIgnoreCase))
            {
                if (session.HasChanges)
                {
                    preferencesService.SetCustomFileOrders(new[] { session.Order });
                    SetActiveGroup(activeGroupPath);
                    ViewModel.StatusText = AppText.Get("FileOrderUpdated_7d0a137");
                }
                sidebarReorderSession = null;
            }
            else
            {
                CancelSidebarReorderPreview();
                await ReorderSidebarDocumentAsync(sourceDocument.Path, target.Path, placement == SidebarFileDropPlacement.Before);
            }
        }
        catch (Exception exception)
        {
            await ShowErrorDialogAsync(AppText.Get("CouldnTReorderTheFile_16e97ad"), exception.Message);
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
        if (!isCompletingSidebarDrop) ClearSidebarDragState();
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
        preferencesService.SetCustomFileOrders(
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
        ViewModel.StatusText = AppText.Get("FileOrderUpdated_7d0a137");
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
        preferencesService.SetCustomFileOrders(new[]
        {
            (IReadOnlyList<string>)sourceOrder,
            (IReadOnlyList<string>)targetOrder,
        });
        RefreshRecentDocumentNavigationItems();
        if (groupNavigationItems.TryGetValue(targetGroup.Path, out NavigationViewItem? targetGroupItem))
        {
            targetGroupItem.IsExpanded = true;
        }
        ViewModel.StatusText = AppText.Format("MovedTo_a12ed70", sourceDocument.DisplayName, targetGroup.DisplayName);
    }

    private void ShowSidebarDropIndicator(NavigationViewItem target, SidebarFileDropPlacement placement)
    {
        if (!ReferenceEquals(sidebarDocumentDropTarget, target))
        {
            ClearSidebarDropIndicator();
            sidebarDocumentDropTarget = target;
        }

        target.BorderBrush = new SolidColorBrush(
            systemSettings.GetColorValue(Windows.UI.ViewManagement.UIColorType.Accent));
        target.BorderThickness = placement switch
        {
            SidebarFileDropPlacement.Before => new Thickness(0, 2, 0, 0),
            SidebarFileDropPlacement.After => new Thickness(0, 0, 0, 2),
            _ => new Thickness(2),
        };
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
        CancelSidebarReorderPreview();
        isCompletingSidebarDrop = false;
        if (sidebarDraggedDocumentItem is not null)
        {
            sidebarDraggedDocumentItem.Opacity = 1;
            sidebarDraggedDocumentItem = null;
        }
    }

    private void CancelSidebarReorderPreview()
    {
        SidebarFileReorderSession? session = sidebarReorderSession;
        sidebarReorderSession = null;
        if (!isDisposed && session is { HasChanges: true })
        {
            ApplySidebarDocumentOrder(Path.GetDirectoryName(session.SourcePath)!, session.OriginalOrder);
        }
    }
}
