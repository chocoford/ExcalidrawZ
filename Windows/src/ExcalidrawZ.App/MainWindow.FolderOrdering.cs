using ExcalidrawZ.App.ViewModels;
using ExcalidrawZ.App.Views;
using ExcalidrawZ.Domain.Documents;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private SidebarNavigationItem? draggedFolderRow;
    private SidebarNavigationItem? folderDropTarget;

    private static string? FolderOrderKey(object? item) => item switch
    {
        SidebarGroupItem { IsDefault: false, LibraryId: { } id } => "group:" + id.ToString("N"),
        SidebarLinkedFolderItem folder => "linked:" + folder.Path,
        _ => null,
    };

    private long FolderOrderRank(object? item) => FolderOrderKey(item) is { } key &&
        preferencesService.Preferences.FolderRanks.TryGetValue(key, out long rank) ? rank : long.MaxValue;

    private IList<object>? FolderSiblings(SidebarNavigationItem row) => row.DataContext switch
    {
        SidebarGroupItem group when Path.GetDirectoryName(group.Path) is { } parent =>
            groupNavigationItems.TryGetValue(parent, out var groupRow) ? groupRow.MenuItems : MyFilesHeader.MenuItems,
        SidebarLinkedFolderItem when LinkedStorageHeader.MenuItems.Contains(row) => LinkedStorageHeader.MenuItems,
        _ => null,
    };

    private void ConfigureFolderOrdering(SidebarNavigationItem row)
    {
        row.RowDragStarting = (source, args) =>
        {
            if (FolderOrderKey(source.DataContext) is null || FolderSiblings(source) is not { } siblings ||
                siblings.OfType<NavigationViewItem>().Count(item => FolderOrderKey(item.DataContext) is not null) < 2)
            { args.Cancel = true; return; }
            draggedFolderRow = source;
            args.AllowedOperations = DataPackageOperation.Move;
            args.Data.SetText("ExcalidrawZ folder order");
        };
        row.RowDragOver = (target, args, before) =>
        {
            if (draggedFolderRow is null) return;
            ClearFolderDropTarget();
            if (!CanReorderFolder(target)) return;
            args.AcceptedOperation = DataPackageOperation.Move;
            args.DragUIOverride.IsCaptionVisible = args.DragUIOverride.IsGlyphVisible = false;
            args.Handled = true;
            folderDropTarget = target;
            ShowSidebarDropIndicator(target, before ? SidebarFileDropPlacement.Before : SidebarFileDropPlacement.After);
        };
        row.RowDropped = (target, args, before) =>
        {
            if (!CanReorderFolder(target)) return;
            args.Handled = true;
            var siblings = FolderSiblings(target)!;
            var ordered = siblings.OfType<NavigationViewItem>().Where(item => FolderOrderKey(item.DataContext) is not null).ToList();
            var source = draggedFolderRow!;
            ordered.Remove(source);
            ordered.Insert(ordered.IndexOf(target) + (before ? 0 : 1), source);
            for (int index = 0; index < ordered.Count; index++)
                preferencesService.Preferences.FolderRanks[FolderOrderKey(ordered[index].DataContext)!] = index;
            EndFolderDrag();
            if (ReferenceEquals(siblings, LinkedStorageHeader.MenuItems))
            {
                ApplyLinkedFolderOrder();
                _ = SaveLinkedFolderCatalogAsync();
            }
            else RefreshRecentDocumentNavigationItems();
            _ = preferencesService.SaveAsync();
        };
        row.RowDragEnded = EndFolderDrag;
        row.RowDragLeft = ClearFolderDropTarget;
    }

    private bool CanReorderFolder(SidebarNavigationItem target) => draggedFolderRow is { } source &&
        !ReferenceEquals(source, target) && FolderOrderKey(target.DataContext) is not null &&
        FolderSiblings(target) is { } siblings && siblings.Contains(source) && siblings.Contains(target);

    private void EndFolderDrag() { draggedFolderRow = null; ClearFolderDropTarget(); }
    private void ClearFolderDropTarget()
    {
        if (folderDropTarget is null) return;
        if (ReferenceEquals(folderDropTarget, sidebarDocumentDropTarget)) ClearSidebarDropIndicator();
        folderDropTarget = null;
    }

    private void ApplyLinkedFolderOrder() => UpdateNavigationItems(LinkedStorageHeader.MenuItems,
        LinkedStorageHeader.MenuItems.OfType<NavigationViewItem>().OrderBy(row => FolderOrderRank(row.DataContext)).ToArray());
}
