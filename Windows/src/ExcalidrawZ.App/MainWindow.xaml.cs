using System.Text.Json;
using ExcalidrawZ.App.ViewModels;
using ExcalidrawZ.Canvas.Bridge;
using ExcalidrawZ.Canvas.Hosting;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Storage.Documents;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow : Window, IDisposable
{
    private enum MainPage
    {
        Home,
        FileHome,
        Collaboration,
        Settings,
        Canvas,
    }

    private readonly AtomicFileDocumentStore documentStore = new();
    private readonly Dictionary<string, TaskCompletionSource<BridgeMessage>> pendingResponses = [];
    private WebViewCanvasHost? canvasHost;
    private string? currentDocumentPath;
    private string? startupDocumentPath;

    public MainWindowViewModel ViewModel { get; } = new();

    public MainWindow(string? startupDocumentPath = null)
    {
        this.startupDocumentPath = startupDocumentPath;
        InitializeComponent();
        SystemBackdrop = new MicaBackdrop();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.Resize(new SizeInt32(1280, 820));
        Title = ViewModel.WindowTitle;
        ViewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(MainWindowViewModel.WindowTitle))
            {
                Title = ViewModel.WindowTitle;
            }
        };

        RootGrid.Loaded += RootGrid_Loaded;
        Closed += MainWindow_Closed;
    }

    public void Dispose()
    {
        canvasHost?.Dispose();
        canvasHost = null;
        GC.SuppressFinalize(this);
    }

    private async void RootGrid_Loaded(object sender, RoutedEventArgs e)
    {
        RootGrid.Loaded -= RootGrid_Loaded;

        try
        {
            canvasHost = new WebViewCanvasHost(CanvasWebView);
            canvasHost.MessageReceived += CanvasHost_MessageReceived;
            canvasHost.MessageRejected += (_, reason) => ViewModel.StatusText = reason;
            canvasHost.ExternalNavigationBlocked += (_, uri) =>
                ViewModel.StatusText = $"Blocked external navigation: {uri.Host}";

            string contentRoot = Path.Combine(AppContext.BaseDirectory, "CanvasContent");
            await canvasHost.InitializeAsync(contentRoot);
        }
        catch (Exception exception)
        {
            ViewModel.StatusText = $"Canvas startup failed: {exception.Message}";
        }
    }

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

    private async void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        if (canvasHost is null)
        {
            return;
        }

        string? destinationPath = currentDocumentPath;
        if (destinationPath is null)
        {
            destinationPath = await PickSavePathAsync();
            if (destinationPath is null)
            {
                return;
            }
        }

        BridgeMessage request = BridgeMessage.Create(BridgeEvents.RequestSnapshot, new { });
        TaskCompletionSource<BridgeMessage> responseSource = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        pendingResponses.Add(request.MessageId, responseSource);

        try
        {
            ViewModel.StatusText = "Saving…";
            canvasHost.Send(request);

            BridgeMessage response = await responseSource.Task.WaitAsync(TimeSpan.FromSeconds(10));
            if (!response.Payload.TryGetProperty("document", out JsonElement documentElement))
            {
                throw new JsonException("The canvas response did not contain a document.");
            }

            ExcalidrawDocument document = ExcalidrawDocument.Parse(documentElement.GetRawText());
            await documentStore.WriteTextAsync(destinationPath, document.ToJson());

            currentDocumentPath = destinationPath;
            ViewModel.DocumentName = Path.GetFileName(destinationPath);
            ViewModel.AddOrPromoteRecentDocument(destinationPath);
            RefreshRecentDocumentNavigationItems();
            ViewModel.IsDirty = false;
            ViewModel.StatusText = "Saved";
            UpdateEmptyStates();
        }
        catch (Exception exception)
        {
            ViewModel.StatusText = $"Save failed: {exception.Message}";
        }
        finally
        {
            pendingResponses.Remove(request.MessageId);
        }
    }

    private async void CanvasHost_MessageReceived(object? sender, BridgeMessage message)
    {
        switch (message.EventName)
        {
            case BridgeEvents.CanvasReady:
                ViewModel.IsCanvasReady = true;
                ViewModel.StatusText = "Canvas bridge ready";
                OpenButton.IsEnabled = true;

                if (startupDocumentPath is not null)
                {
                    string documentPath = startupDocumentPath;
                    startupDocumentPath = null;

                    try
                    {
                        await OpenDocumentAsync(documentPath);
                    }
                    catch (Exception exception)
                    {
                        ViewModel.StatusText = $"Open failed: {exception.Message}";
                    }
                }
                break;

            case BridgeEvents.DocumentChanged:
                if (message.Payload.TryGetProperty("isDirty", out JsonElement isDirty) &&
                    isDirty.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    ViewModel.IsDirty = currentDocumentPath is null || isDirty.GetBoolean();
                }
                break;

            case BridgeEvents.DocumentSnapshot:
                if (message.CorrelationId is not null &&
                    pendingResponses.TryGetValue(
                        message.CorrelationId,
                        out TaskCompletionSource<BridgeMessage>? snapshotSource))
                {
                    snapshotSource.TrySetResult(message);
                }
                break;

            case BridgeEvents.BridgeError:
                string error = message.Payload.TryGetProperty("message", out JsonElement errorMessage)
                    ? errorMessage.GetString() ?? "Canvas reported an error"
                    : "Canvas reported an error";
                ViewModel.StatusText = $"Canvas error: {error}";

                if (message.CorrelationId is not null &&
                    pendingResponses.TryGetValue(
                        message.CorrelationId,
                        out TaskCompletionSource<BridgeMessage>? errorSource))
                {
                    errorSource.TrySetException(new InvalidOperationException(error));
                }
                break;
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

    private async void ShellNavigationView_ItemInvoked(
        NavigationView sender,
        NavigationViewItemInvokedEventArgs args)
    {
        if (args.IsSettingsInvoked)
        {
            ViewModel.StatusText = "Settings";
            ShowPage(MainPage.Settings);
            return;
        }

        FrameworkElement? invokedContainer = args.InvokedItemContainer as FrameworkElement;
        SidebarDocumentItem? document = args.InvokedItem as SidebarDocumentItem ??
            invokedContainer?.DataContext as SidebarDocumentItem;
        if (document is not null)
        {
            try
            {
                await OpenDocumentAsync(document.Path);
                ShellNavigationView.SelectedItem = args.InvokedItemContainer;
            }
            catch (Exception exception)
            {
                ViewModel.StatusText = $"Open failed: {exception.Message}";
            }
            return;
        }

        SidebarLinkedFolderItem? linkedFolder = args.InvokedItem as SidebarLinkedFolderItem ??
            invokedContainer?.DataContext as SidebarLinkedFolderItem;
        if (linkedFolder is not null)
        {
            ViewModel.StatusText = $"Linked folder: {linkedFolder.DisplayName}";
            return;
        }

        string? tag = (args.InvokedItemContainer as NavigationViewItem)?.Tag?.ToString();
        switch (tag)
        {
            case "Home":
                ShowPage(MainPage.Home);
                break;
            case "Collaboration":
                ShowPage(MainPage.Collaboration);
                break;
            case "FileHome":
                HomeSearchBox.Text = string.Empty;
                ViewModel.FilterDocuments();
                UpdateEmptyStates();
                ShowPage(MainPage.FileHome);
                break;
        }
    }

    private void HomeSearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        ViewModel.FilterDocuments(sender.Text);
        UpdateEmptyStates();
    }

    private void NewDrawingButton_Click(object sender, RoutedEventArgs e)
    {
        if (canvasHost is null || !ViewModel.IsCanvasReady)
        {
            return;
        }

        canvasHost.Send(BridgeMessage.Create(
            BridgeEvents.OpenDocument,
            new
            {
                document = new
                {
                    type = "excalidraw",
                    version = 2,
                    source = "https://excalidrawz.com",
                    elements = Array.Empty<object>(),
                    appState = new
                    {
                        viewBackgroundColor = "#ffffff",
                    },
                    files = new Dictionary<string, object>(),
                },
                fileName = "Untitled.excalidraw",
            }));

        currentDocumentPath = null;
        ViewModel.DocumentName = "Untitled.excalidraw";
        ViewModel.IsDirty = true;
        ViewModel.StatusText = "New drawing";
        SaveButton.IsEnabled = true;
        ShowPage(MainPage.Canvas);
    }

    private void NewFolderButton_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.StatusText = "Folder creation will be connected with the Windows file library next.";
        ShowPage(MainPage.FileHome);
    }

    private void NewGroupButton_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.StatusText = "Group creation will be connected next.";
        ShowPage(MainPage.FileHome);
    }

    private async void LinkLocalFolderMenuItem_Click(object sender, RoutedEventArgs e)
    {
        await LinkLocalFolderAsync();
    }

    private void CollaborationNameTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        bool hasDisplayName = !string.IsNullOrWhiteSpace(CollaborationNameTextBox.Text);
        CreateRoomButton.IsEnabled = hasDisplayName;
        JoinRoomButton.IsEnabled = hasDisplayName;
        if (hasDisplayName)
        {
            CollaborationStatusBar.IsOpen = false;
        }
    }

    private void CreateRoomButton_Click(object sender, RoutedEventArgs e)
    {
        ShowCollaborationPreviewStatus("Room creation");
    }

    private void JoinRoomButton_Click(object sender, RoutedEventArgs e)
    {
        ShowCollaborationPreviewStatus("Joining rooms");
    }

    private void ShowCollaborationPreviewStatus(string action)
    {
        CollaborationStatusBar.Title = $"{action} is not connected yet";
        CollaborationStatusBar.Message =
            "The Windows collaboration Home is ready; encrypted room transport is the next implementation step.";
        CollaborationStatusBar.IsOpen = true;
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

    private void SortButton_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.StatusText = "Files are sorted by most recently opened.";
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
        ViewModel.DocumentName = fileName;
        ViewModel.AddOrPromoteRecentDocument(path);
        RefreshRecentDocumentNavigationItems();
        ViewModel.IsDirty = false;
        ViewModel.StatusText = "Document opened";
        SaveButton.IsEnabled = true;
        UpdateEmptyStates();
        ShowPage(MainPage.Canvas);
    }

    private async Task<string?> PickSavePathAsync()
    {
        FileSavePicker picker = new()
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = "Untitled",
        };
        picker.FileTypeChoices.Add("Excalidraw drawing", [".excalidraw"]);

        nint windowHandle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, windowHandle);
        StorageFile? file = await picker.PickSaveFileAsync();
        return file?.Path;
    }

    private void UpdateEmptyStates()
    {
        Visibility emptyVisibility = ViewModel.FilteredDocuments.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        HomeRecentEmptyText.Visibility = emptyVisibility;
        FileHomeEmptyState.Visibility = emptyVisibility;
    }

    private void RefreshRecentDocumentNavigationItems()
    {
        DefaultFilesNavigationItem.MenuItems.Clear();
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
        }

        DefaultFilesNavigationItem.IsExpanded = ViewModel.RecentDocuments.Count > 0;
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

    private void ShowPage(MainPage page)
    {
        HomePage.Visibility = page == MainPage.Home ? Visibility.Visible : Visibility.Collapsed;
        FileHomePage.Visibility = page == MainPage.FileHome ? Visibility.Visible : Visibility.Collapsed;
        CollaborationPage.Visibility = page == MainPage.Collaboration
            ? Visibility.Visible
            : Visibility.Collapsed;
        SettingsPage.Visibility = page == MainPage.Settings
            ? Visibility.Visible
            : Visibility.Collapsed;
        CanvasPage.Visibility = page == MainPage.Canvas ? Visibility.Visible : Visibility.Collapsed;

        CollaborationEntranceStoryboard.Stop();
        if (page == MainPage.Collaboration)
        {
            CollaborationEntranceStoryboard.Begin();
        }

        ShellNavigationView.SelectedItem = page switch
        {
            MainPage.Home => HomeNavigationItem,
            MainPage.FileHome or MainPage.Canvas => DefaultFilesNavigationItem,
            MainPage.Collaboration => CollaborationNavigationItem,
            _ => ShellNavigationView.SelectedItem,
        };
    }

    private void MainWindow_Closed(object sender, WindowEventArgs args)
    {
        Dispose();
    }
}

internal sealed record SidebarLinkedFolderItem(string DisplayName, string Path);
