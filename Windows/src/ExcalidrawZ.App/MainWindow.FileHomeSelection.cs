using ExcalidrawZ.App.ViewModels;
using ExcalidrawZ.App.Views;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Core;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private const string FileHomeDrawingDragFormat = "ExcalidrawZ.FileHomeDrawings";
    private Point fileHomeSelectionStart;
    private uint? fileHomeSelectionPointer;
    private SidebarDocumentItem[] fileHomeSelectionBeforeDrag = [];
    private SidebarDocumentItem[]? fileHomeDraggedDocuments;
    private bool isMovingFileHomeSelection;

    private async void FileHomeGroupCard_Invoked(object? sender, EventArgs args)
    {
        if (sender is not FileHomeItemView { Document: { } document } card ||
            fileHomeDraggedDocuments is not null || isMovingFileHomeSelection) return;

        var selected = FileHomeDocumentsGrid.SelectedItems;
        if (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down))
        {
            if (!selected.Remove(document)) selected.Add(document);
            return;
        }

        selected.Clear();
        await OpenDocumentFromItemAsync(document, card.TransitionSource);
    }

    private void FileHomeSelection_PointerPressed(object sender, PointerRoutedEventArgs args)
    {
        if (fileHomeSelectionPointer.HasValue || isMovingFileHomeSelection ||
            args.Pointer.PointerDeviceType != PointerDeviceType.Mouse ||
            !args.GetCurrentPoint(FileHomeSelectionSurface).Properties.IsLeftButtonPressed) return;

        for (DependencyObject? element = args.OriginalSource as DependencyObject;
             element is not null && !ReferenceEquals(element, FileHomeSelectionSurface);
             element = VisualTreeHelper.GetParent(element))
        {
            if (element is FileHomeItemView or ScrollBar) return;
        }

        if (!FileHomeSelectionSurface.CapturePointer(args.Pointer)) return;
        fileHomeSelectionPointer = args.Pointer.PointerId;
        fileHomeSelectionStart = args.GetCurrentPoint(FileHomeSelectionSurface).Position;
        fileHomeSelectionBeforeDrag = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down)
            ? FileHomeDocumentsGrid.SelectedItems.OfType<SidebarDocumentItem>().ToArray() : [];
        if (fileHomeSelectionBeforeDrag.Length == 0) FileHomeDocumentsGrid.SelectedItems.Clear();
        args.Handled = true;
    }

    private void FileHomeSelection_PointerMoved(object sender, PointerRoutedEventArgs args)
    {
        if (fileHomeSelectionPointer != args.Pointer.PointerId) return;
        Point pointer = args.GetCurrentPoint(FileHomeSelectionSurface).Position;
        Point position = new(Math.Clamp(pointer.X, 0, FileHomeSelectionSurface.ActualWidth),
            Math.Clamp(pointer.Y, 0, FileHomeSelectionSurface.ActualHeight));
        Rect area = new(fileHomeSelectionStart, position);
        if (FileHomeSelectionRectangle.Visibility == Visibility.Collapsed && area.Width < 4 && area.Height < 4) return;

        FileHomeSelectionRectangle.Width = area.Width;
        FileHomeSelectionRectangle.Height = area.Height;
        Microsoft.UI.Xaml.Controls.Canvas.SetLeft(FileHomeSelectionRectangle, area.Left);
        Microsoft.UI.Xaml.Controls.Canvas.SetTop(FileHomeSelectionRectangle, area.Top);
        FileHomeSelectionRectangle.Visibility = Visibility.Visible;

        var selection = fileHomeSelectionBeforeDrag.ToHashSet();
        if (FileHomeDocumentsGrid.ItemsPanelRoot is not { } items) return;
        foreach (GridViewItem container in items.Children.OfType<GridViewItem>())
        {
            if (FileHomeDocumentsGrid.ItemFromContainer(container) is not SidebarDocumentItem document) continue;
            Rect bounds = container.TransformToVisual(FileHomeSelectionSurface)
                .TransformBounds(new Rect(0, 0, Math.Max(0, container.ActualWidth - 12), Math.Max(0, container.ActualHeight - 12)));
            if (area.Left < bounds.Right && area.Right > bounds.Left && area.Top < bounds.Bottom && area.Bottom > bounds.Top)
                selection.Add(document);
        }

        var selected = FileHomeDocumentsGrid.SelectedItems;
        foreach (SidebarDocumentItem document in selected.OfType<SidebarDocumentItem>().ToArray())
            if (!selection.Remove(document)) selected.Remove(document);
        foreach (SidebarDocumentItem document in selection) selected.Add(document);
        args.Handled = true;
    }

    private void FileHomeSelection_PointerReleased(object sender, PointerRoutedEventArgs args)
    {
        if (fileHomeSelectionPointer != args.Pointer.PointerId) return;
        FileHomeSelection_PointerMoved(sender, args);
        EndFileHomeSelection();
        FileHomeSelectionSurface.ReleasePointerCapture(args.Pointer);
        args.Handled = true;
    }

    private void FileHomeSelection_PointerCaptureLost(object sender, PointerRoutedEventArgs args)
    {
        if (fileHomeSelectionPointer == args.Pointer.PointerId) EndFileHomeSelection();
    }

    private void EndFileHomeSelection()
    {
        fileHomeSelectionPointer = null;
        fileHomeSelectionBeforeDrag = [];
        FileHomeSelectionRectangle.Visibility = Visibility.Collapsed;
    }

    private void FileHomeCard_DragStarting(UIElement sender, DragStartingEventArgs args)
    {
        if (sender is not FileHomeItemView { Document: { } document } ||
            isMovingFileHomeSelection || isTemporaryFileHome)
        {
            args.Cancel = true;
            return;
        }

        var selected = FileHomeDocumentsGrid.SelectedItems;
        fileHomeDraggedDocuments = selected.Contains(document)
            ? ViewModel.GroupDocuments.Where(selected.Contains).ToArray()
            : [document];
        if (fileHomeDraggedDocuments.Any(item => item.IsCloudPlaceholder))
        {
            fileHomeDraggedDocuments = null;
            args.Cancel = true;
            return;
        }
        args.AllowedOperations = DataPackageOperation.Move;
        args.Data.SetData(FileHomeDrawingDragFormat, FileHomeDrawingDragFormat);
    }

    private void FileHomeCard_DropCompleted(UIElement sender, DropCompletedEventArgs args)
    {
        fileHomeDraggedDocuments = null;
        ClearSidebarDropIndicator();
    }

    private bool CanDropFileHomeSelection(string destination, DragEventArgs args)
    {
        if (fileHomeDraggedDocuments is not { Length: > 0 } documents ||
            !args.DataView.Contains(FileHomeDrawingDragFormat) || isMovingFileHomeSelection) return false;

        var destinationCloud = CloudSessionForPath(destination);
        if (IsPathInside(destination, CloudDataPath) && destinationCloud is null) return false;
        bool destinationManaged = libraryWorkspace.IsInLibrary(destination);
        if (!destinationManaged && FindLinkedFolderRoot(destination) is null) return false;

        return documents.All(document =>
            !string.Equals(Path.GetDirectoryName(document.Path), destination, StringComparison.OrdinalIgnoreCase) &&
            (destinationManaged ? libraryWorkspace.IsInLibrary(document.Path) : FindLinkedFolderRoot(document.Path) is not null) &&
            (IsPathInside(document.Path, CloudDataPath)
                ? destinationCloud is not null && ReferenceEquals(destinationCloud, CloudSessionForPath(document.Path))
                : destinationCloud is null));
    }

    private void FileHomeFolder_DragOver(object sender, DragEventArgs args)
    {
        if (sender is FrameworkElement { DataContext: HomeFolderItem folder } &&
            CanDropFileHomeSelection(folder.Path, args))
            PreviewFileHomeDrop(args);
    }

    private async void FileHomeFolder_Drop(object sender, DragEventArgs args)
    {
        if (sender is FrameworkElement { DataContext: HomeFolderItem folder })
            await DropFileHomeSelectionAsync(folder.Path, args);
    }

    private void PreviewFileHomeDrop(DragEventArgs args)
    {
        AcceptFileHomeDrop(args);
        if (fileHomeDraggedDocuments is { Length: > 1 } documents)
            args.DragUIOverride.Caption = AppText.Format("Items_07726fb", documents.Length);
    }

    private static void AcceptFileHomeDrop(DragEventArgs args)
    {
        args.AcceptedOperation = DataPackageOperation.Move;
        args.Handled = true;
    }

    private async Task DropFileHomeSelectionAsync(string destination, DragEventArgs args)
    {
        if (!CanDropFileHomeSelection(destination, args) || fileHomeDraggedDocuments is not { } documents) return;
        AcceptFileHomeDrop(args);
        var deferral = args.GetDeferral();
        isMovingFileHomeSelection = true;
        ClearSidebarDropIndicator();
        try
        {
            if (!Directory.Exists(destination))
            {
                args.AcceptedOperation = DataPackageOperation.None;
                return;
            }

            Dictionary<string, string> movedFromFolders = new(StringComparer.OrdinalIgnoreCase);
            string? lastMovedPath = null;
            foreach (SidebarDocumentItem document in documents)
            {
                string sourcePath = document.Path;
                string? movedPath = await MoveDocumentAsync(document, destination, activateDestination: false,
                    refreshNavigation: false, reopenMovedDrawing: false);
                if (movedPath is null) break;
                lastMovedPath = movedPath;
                if (Path.GetDirectoryName(sourcePath) is { } parent)
                    movedFromFolders.TryAdd(parent, sourcePath);
                FileHomeDocumentsGrid.SelectedItems.Remove(document);
            }
            foreach (string source in movedFromFolders.Values) await RefreshLinkedDocumentFolderAsync(source);
            if (lastMovedPath is not null) await RefreshLinkedDocumentFolderAsync(lastMovedPath);
            RefreshRecentDocumentNavigationItems();
        }
        catch (Exception exception)
        {
            await ShowErrorDialogAsync(AppText.Get("CouldnTMoveTheFile_08aed8e"), exception.Message);
        }
        finally
        {
            isMovingFileHomeSelection = false;
            deferral.Complete();
        }
    }
}
