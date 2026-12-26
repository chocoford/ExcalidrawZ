using ExcalidrawZ.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private const string FileHomeDrawingDragFormat = "ExcalidrawZ.FileHomeDrawings";
    private SidebarDocumentItem[]? fileHomeDraggedDocuments;
    private bool isMovingFileHomeSelection;

    private void InitializeFileHomeCards()
    {
        FileHomeDocumentsGrid.CanInteract = () => fileHomeDraggedDocuments is null && !isMovingFileHomeSelection;
        FileHomeDocumentsGrid.OpenRequested += FileHomeCard_OpenRequested;
        FileHomeDocumentsGrid.CreateCardMenu = item => item is SidebarDocumentItem document
            ? CreateDocumentContextFlyout(document) : null;
    }

    private async void FileHomeCard_OpenRequested(object item, GridViewItem container)
    {
        if (item is SidebarDocumentItem document)
            await OpenDocumentFromItemAsync(document, FindFileCardCover(container));
    }

    private void FileHomeCards_DragItemsStarting(object sender, DragItemsStartingEventArgs args)
    {
        var dragging = args.Items.OfType<SidebarDocumentItem>().ToHashSet();
        if (dragging.Count == 0 || isMovingFileHomeSelection || isTemporaryFileHome ||
            dragging.Any(document => document.IsCloudPlaceholder))
        {
            args.Cancel = true;
            return;
        }

        fileHomeDraggedDocuments = ViewModel.GroupDocuments.Where(dragging.Contains).ToArray();
        args.Data.RequestedOperation = DataPackageOperation.Move;
        args.Data.SetData(FileHomeDrawingDragFormat, FileHomeDrawingDragFormat);
    }

    private void FileHomeCards_DragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args)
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
