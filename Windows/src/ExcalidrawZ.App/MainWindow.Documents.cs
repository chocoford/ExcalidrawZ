using ExcalidrawZ.App.ViewModels;
using ExcalidrawZ.Canvas.Bridge;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Storage.Documents;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private async void OpenButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            FileOpenPicker picker = new()
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                ViewMode = PickerViewMode.List,
            };
            picker.FileTypeFilter.Add(".excalidraw");
            picker.FileTypeFilter.Add(".json");

            nint windowHandle = WinRT.Interop.WindowNative.GetWindowHandle(this);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, windowHandle);

            StorageFile? file = await picker.PickSingleFileAsync();
            if (file is null)
            {
                return;
            }

            await OpenDocumentAsync(file.Path);
        }
        catch (Exception exception)
        {
            ViewModel.StatusText = $"Open failed: {exception.Message}";
        }
    }

    private async void RecentDocumentsList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not SidebarDocumentItem document)
        {
            return;
        }

        try
        {
            await OpenDocumentAsync(document.Path);
        }
        catch (Exception exception)
        {
            ViewModel.StatusText = $"Open failed: {exception.Message}";
        }
    }

    private async void NewFileButton_Click(object sender, RoutedEventArgs e)
    {
        await CreateNewFileAsync();
    }

    private async void NewFileSplitButton_Click(SplitButton sender, SplitButtonClickEventArgs args)
    {
        await CreateNewFileAsync();
    }

    private async void NewFileKeyboardAccelerator_Invoked(
        KeyboardAccelerator sender,
        KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        await CreateNewFileAsync();
    }

    private async Task CreateNewFileAsync()
    {
        if (isCreatingDocument)
        {
            return;
        }

        isCreatingDocument = true;
        try
        {
            ViewModel.StatusText = "Creating new file…";
            CreatedLibraryDocument created = await defaultLibraryDocuments.CreateAsync();

            if (canvasHost is not null && ViewModel.IsCanvasReady)
            {
                await OpenDocumentAsync(created.Path);
                ViewModel.StatusText = "New file";
            }
            else
            {
                startupDocumentPath = created.Path;
                currentDocumentPath = created.Path;
                ViewModel.DocumentName = created.DisplayName;
                ViewModel.AddOrPromoteRecentDocument(created.Path);
                RefreshRecentDocumentNavigationItems();
                ViewModel.IsDirty = false;
                ViewModel.StatusText = "Preparing canvas…";
                UpdateEmptyStates();
                ShowPage(MainPage.Canvas);
            }
        }
        catch (Exception exception)
        {
            ViewModel.StatusText = $"New file failed: {exception.Message}";
        }
        finally
        {
            isCreatingDocument = false;
        }
    }

    private void NewFolderButton_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.StatusText = "Folder creation will be connected with the Windows file library next.";
        ShowPage(MainPage.FileHome);
    }

    private async void LinkLocalFolderMenuItem_Click(object sender, RoutedEventArgs e)
    {
        await LinkLocalFolderAsync();
    }

    private async Task LinkLocalFolderAsync()
    {
        try
        {
            FolderPicker picker = new()
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            };
            picker.FileTypeFilter.Add("*");

            nint windowHandle = WinRT.Interop.WindowNative.GetWindowHandle(this);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, windowHandle);

            StorageFolder? folder = await picker.PickSingleFolderAsync();
            if (folder is not null)
            {
                AddLinkedFolderNavigationItem(folder.Name, folder.Path);
                ViewModel.StatusText = $"Linked folder: {folder.Name}";
            }
        }
        catch (Exception exception)
        {
            ViewModel.StatusText = $"Link folder failed: {exception.Message}";
        }
    }

    private async Task OpenDocumentAsync(string path)
    {
        string json = await File.ReadAllTextAsync(path);
        ExcalidrawDocument document = ExcalidrawDocument.Parse(json);
        string fileName = Path.GetFileName(path);

        canvasHost?.Send(BridgeMessage.Create(
            BridgeEvents.OpenDocument,
            new
            {
                document = document.Root,
                fileName,
            }));

        currentDocumentPath = path;
        ViewModel.DocumentName = Path.GetFileNameWithoutExtension(path);
        ViewModel.AddOrPromoteRecentDocument(path);
        RefreshRecentDocumentNavigationItems();
        ViewModel.IsDirty = false;
        ViewModel.StatusText = "Document opened";
        UpdateEmptyStates();
        ShowPage(MainPage.Canvas);
    }

    private void UpdateEmptyStates()
    {
        Visibility emptyVisibility = ViewModel.FilteredDocuments.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        HomeRecentEmptyText.Visibility = emptyVisibility;
        FileHomeEmptyState.Visibility = emptyVisibility;
    }

    private void LoadDefaultLibraryDocuments()
    {
        try
        {
            if (Directory.Exists(defaultGroupPath))
            {
                foreach (string path in Directory
                    .EnumerateFiles(defaultGroupPath, "*.excalidraw", SearchOption.TopDirectoryOnly)
                    .OrderBy(File.GetLastWriteTimeUtc))
                {
                    ViewModel.AddOrPromoteRecentDocument(path);
                }
            }

            RefreshRecentDocumentNavigationItems();
            UpdateEmptyStates();
        }
        catch (Exception exception)
        {
            ViewModel.StatusText = $"Library load failed: {exception.Message}";
        }
    }

    private void RefreshRecentDocumentNavigationItems()
    {
        DefaultFilesNavigationItem.MenuItems.Clear();
        documentNavigationItems.Clear();
        foreach (SidebarDocumentItem document in ViewModel.RecentDocuments)
        {
            NavigationViewItem item = new()
            {
                Content = document.DisplayName,
                DataContext = document,
                Icon = new FontIcon
                {
                    FontSize = 14,
                    Glyph = "\uE8A5",
                },
            };
            ToolTipService.SetToolTip(item, document.Path);
            DefaultFilesNavigationItem.MenuItems.Add(item);
            documentNavigationItems[document.Path] = item;
        }

        DefaultFilesNavigationItem.IsExpanded = ViewModel.RecentDocuments.Count > 0;
        SelectActiveDocumentNavigationItem();
    }

    private void SelectActiveDocumentNavigationItem()
    {
        if (currentDocumentPath is not null &&
            documentNavigationItems.TryGetValue(currentDocumentPath, out NavigationViewItem? item))
        {
            ShellNavigationView.SelectedItem = item;
        }
    }

    private void AddLinkedFolderNavigationItem(string displayName, string path)
    {
        bool alreadyLinked = LinkedStorageHeader.MenuItems
            .OfType<NavigationViewItem>()
            .Select(item => item.DataContext)
            .OfType<SidebarLinkedFolderItem>()
            .Any(item => string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase));
        if (alreadyLinked)
        {
            return;
        }

        SidebarLinkedFolderItem linkedFolder = new(displayName, path);
        NavigationViewItem navigationItem = new()
        {
            Content = displayName,
            DataContext = linkedFolder,
            Icon = new FontIcon
            {
                FontSize = 14,
                Glyph = "\uE8B7",
            },
        };
        ToolTipService.SetToolTip(navigationItem, path);

        LinkedStorageHeader.MenuItems.Add(navigationItem);
        LinkedStorageHeader.IsExpanded = true;
    }
}

internal sealed record SidebarLinkedFolderItem(string DisplayName, string Path);
