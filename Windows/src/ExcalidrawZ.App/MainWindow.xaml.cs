using System.Text.Json;
using ExcalidrawZ.App.ViewModels;
using ExcalidrawZ.Canvas.Bridge;
using ExcalidrawZ.Canvas.Hosting;
using ExcalidrawZ.Canvas.Input;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Storage.Documents;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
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

    private enum CanvasToolbarSizeClass
    {
        Dense,
        Compact,
        Regular,
        Expanded,
    }

    private readonly AtomicFileDocumentStore documentStore = new();
    private readonly DefaultLibraryDocumentService defaultLibraryDocuments;
    private readonly string defaultGroupPath;
    private readonly Dictionary<string, TaskCompletionSource<BridgeMessage>> pendingResponses = [];
    private readonly Dictionary<string, NavigationViewItem> documentNavigationItems =
        new(StringComparer.OrdinalIgnoreCase);
    private WebViewCanvasHost? canvasHost;
    private string? currentDocumentPath;
    private string? startupDocumentPath;
    private bool isCreatingDocument;
    private MainPage currentPage = MainPage.Home;
    private string activeToolbarTool = "selection";
    private string selectedTheme = "system";

    public MainWindowViewModel ViewModel { get; } = new();

    public MainWindow(string? startupDocumentPath = null)
    {
        this.startupDocumentPath = startupDocumentPath;
        defaultGroupPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ExcalidrawZ",
            "documents",
            "default");
        defaultLibraryDocuments = new DefaultLibraryDocumentService(documentStore, defaultGroupPath);
        InitializeComponent();
        LoadDefaultLibraryDocuments();
        RootGrid.SizeChanged += RootGrid_SizeChanged;
        RootGrid.ActualThemeChanged += RootGrid_ActualThemeChanged;
        ShellNavigationView.RegisterPropertyChangedCallback(
            NavigationView.IsPaneOpenProperty,
            (_, _) => UpdateCanvasToolbarLayout());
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
        RootGrid.ActualThemeChanged -= RootGrid_ActualThemeChanged;
        canvasHost?.Dispose();
        canvasHost = null;
        GC.SuppressFinalize(this);
    }

    private async void RootGrid_Loaded(object sender, RoutedEventArgs e)
    {
        RootGrid.Loaded -= RootGrid_Loaded;
        SetActiveToolbarTool(activeToolbarTool);
        UpdateCanvasToolbarLayout();

        try
        {
            if (startupDocumentPath is not null)
            {
                ShowPage(MainPage.Canvas);
            }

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
            ViewModel.DocumentName = Path.GetFileNameWithoutExtension(destinationPath);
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
                CanvasToolbar.IsHitTestVisible = true;
                CanvasToolbar.Opacity = 1;
                SyncCanvasTheme();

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

            case BridgeEvents.ToolChanged:
                if (message.Payload.TryGetProperty("tool", out JsonElement activeTool))
                {
                    SetActiveToolbarTool(activeTool.GetString());
                }
                break;

            case BridgeEvents.ToolLockChanged:
                if (message.Payload.TryGetProperty("isLocked", out JsonElement isLocked) &&
                    isLocked.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    bool toolIsLocked = isLocked.GetBoolean();
                    ToolLockButton.IsChecked = toolIsLocked;
                    ToolLockIcon.Glyph = toolIsLocked ? "\uE72E" : "\uE785";
                    ApplyToolbarToggleVisual(ToolLockButton, toolIsLocked);
                }
                break;

            case BridgeEvents.KeyboardAction:
                if (message.Payload.TryGetProperty("key", out JsonElement keyboardKey) &&
                    keyboardKey.GetString() is string key)
                {
                    HandleCanvasKeyboardAction(key);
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

    private void CanvasToolButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not AppBarToggleButton button ||
            button.Tag is not string tool)
        {
            return;
        }

        ActivateCanvasTool(tool);
    }

    private void CanvasToolMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleMenuFlyoutItem { Tag: string tool })
        {
            ActivateCanvasTool(tool);
        }
    }

    private void ActivateCanvasTool(string tool)
    {
        if (canvasHost is null || !ViewModel.IsCanvasReady)
        {
            return;
        }

        SetActiveToolbarTool(tool);
        canvasHost.Send(BridgeMessage.Create(BridgeEvents.SetTool, new { tool }));
    }

    private void HandleCanvasKeyboardAction(string key)
    {
        if (canvasHost is null || !ViewModel.IsCanvasReady)
        {
            return;
        }

        if (CanvasKeyboardShortcuts.TryGetTool(key, out string? tool) && tool is not null)
        {
            ActivateCanvasTool(tool);
            return;
        }

        if (CanvasKeyboardShortcuts.IsToolLockKey(key))
        {
            canvasHost.Send(BridgeMessage.Create(BridgeEvents.ToggleToolLock, new { }));
            return;
        }

        if (CanvasKeyboardShortcuts.IsForwardedAction(key))
        {
            canvasHost.Send(BridgeMessage.Create(
                BridgeEvents.PerformKeyboardAction,
                new { key }));
        }
    }

    private void ToolLockButton_Click(object sender, RoutedEventArgs e)
    {
        if (canvasHost is null || !ViewModel.IsCanvasReady)
        {
            return;
        }

        canvasHost.Send(BridgeMessage.Create(BridgeEvents.ToggleToolLock, new { }));
    }

    private void SetActiveToolbarTool(string? tool)
    {
        if (string.IsNullOrWhiteSpace(tool))
        {
            return;
        }

        activeToolbarTool = tool;
        foreach (AppBarToggleButton button in GetCanvasToolButtons())
        {
            bool isActive = string.Equals(
                button.Tag?.ToString(),
                tool,
                StringComparison.Ordinal);
            button.IsChecked = isActive;
            ApplyToolbarToggleVisual(button, isActive);
        }

        AppBarToggleButton? activeButton = GetCanvasToolButtons().FirstOrDefault(
            button => string.Equals(button.Tag?.ToString(), tool, StringComparison.Ordinal));
        if (activeButton is not null)
        {
            DenseToolPickerButton.Label = activeButton.Label;
            ToolTipService.SetToolTip(DenseToolPickerButton, activeButton.Label);
            SetDenseToolPickerIcon(tool);
            DenseToolPickerIcon.Foreground = ToolbarBrush("CanvasToolbarActiveForegroundBrush");
        }

        UpdateCanvasToolbarLayout();
    }

    private IEnumerable<AppBarToggleButton> GetCanvasToolButtons()
    {
        yield return SelectionToolButton;
        yield return RectangleToolButton;
        yield return DiamondToolButton;
        yield return EllipseToolButton;
        yield return ArrowToolButton;
        yield return LineToolButton;
        yield return DrawToolButton;
        yield return TextToolButton;
        yield return ImageToolButton;
        yield return EraserToolButton;
        yield return LaserToolButton;
        yield return HandToolButton;
        yield return FrameToolButton;
        yield return LassoToolButton;
        yield return WebEmbedToolButton;
        yield return MagicFrameToolButton;
    }

    private void RootGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateCanvasToolbarLayout();
    }

    private void UpdateCanvasToolbarLayout()
    {
        double width = RootGrid.ActualWidth;
        bool hasSidebar = ShellNavigationView.IsPaneOpen;
        CanvasToolbarSizeClass sizeClass = hasSidebar
            ? width switch
            {
                < 1330 => CanvasToolbarSizeClass.Dense,
                < 1480 => CanvasToolbarSizeClass.Compact,
                < 1680 => CanvasToolbarSizeClass.Regular,
                _ => CanvasToolbarSizeClass.Expanded,
            }
            : width switch
            {
                < 1170 => CanvasToolbarSizeClass.Dense,
                < 1330 => CanvasToolbarSizeClass.Compact,
                < 1510 => CanvasToolbarSizeClass.Regular,
                _ => CanvasToolbarSizeClass.Expanded,
            };

        List<AppBarToggleButton> tools = GetCanvasToolButtons().ToList();
        int primaryCount = sizeClass switch
        {
            CanvasToolbarSizeClass.Dense => 0,
            CanvasToolbarSizeClass.Compact => 6,
            CanvasToolbarSizeClass.Regular => 9,
            _ => tools.Count,
        };

        DenseToolPickerButton.Visibility = sizeClass == CanvasToolbarSizeClass.Dense
            ? Visibility.Visible
            : Visibility.Collapsed;

        for (int index = 0; index < tools.Count; index++)
        {
            bool isVisible = index < primaryCount;
            tools[index].Visibility = isVisible ? Visibility.Visible : Visibility.Collapsed;
            tools[index].BorderThickness = isVisible && index < primaryCount - 1
                ? new Thickness(0, 0, 1, 0)
                : new Thickness(0);
        }

        ConfigureToolMenu(DenseToolPickerButton, tools);
        List<AppBarToggleButton> overflowTools = tools.Skip(primaryCount).ToList();
        bool activeToolIsInOverflow = overflowTools.Any(
            button => string.Equals(
                button.Tag?.ToString(),
                activeToolbarTool,
                StringComparison.Ordinal));
        ToolbarOverflowIcon.Foreground = ToolbarBrush(
            activeToolIsInOverflow
                ? "CanvasToolbarActiveForegroundBrush"
                : "CanvasToolbarInactiveForegroundBrush");
        bool showsOverflow = sizeClass is
            CanvasToolbarSizeClass.Compact or CanvasToolbarSizeClass.Regular;
        ToolbarOverflowSurface.Visibility = showsOverflow
            ? Visibility.Visible
            : Visibility.Collapsed;
        ConfigureToolMenu(ToolbarOverflowButton, overflowTools);
    }

    private void ApplyToolbarToggleVisual(AppBarToggleButton button, bool isActive)
    {
        button.Background = ToolbarBrush(
            isActive
                ? "CanvasToolbarActiveFillBrush"
                : "CanvasToolbarTransparentBrush");
        Brush foreground = ToolbarBrush(
            isActive
                ? "CanvasToolbarActiveForegroundBrush"
                : "CanvasToolbarInactiveForegroundBrush");
        button.Foreground = foreground;
        if (button.Icon is FontIcon icon)
        {
            icon.Foreground = foreground;
        }
    }

    private Brush ToolbarBrush(string resourceKey)
    {
        return (Brush)RootGrid.Resources[resourceKey];
    }

    private void ConfigureToolMenu(
        AppBarButton owner,
        IEnumerable<AppBarToggleButton> toolButtons)
    {
        MenuFlyout flyout = new();
        foreach (AppBarToggleButton button in toolButtons)
        {
            string? tool = button.Tag?.ToString();
            if (tool is null)
            {
                continue;
            }

            ToggleMenuFlyoutItem item = new()
            {
                IsChecked = string.Equals(tool, activeToolbarTool, StringComparison.Ordinal),
                Tag = tool,
                Text = button.Label,
            };
            item.Click += CanvasToolMenuItem_Click;
            flyout.Items.Add(item);
        }

        owner.Flyout = flyout;
    }

    private void SetDenseToolPickerIcon(string tool)
    {
        (string glyph, string fontFamily) = tool switch
        {
            "rectangle" => ("\u25A1", "Segoe UI Symbol"),
            "diamond" => ("\u25C7", "Segoe UI Symbol"),
            "ellipse" => ("\u25CB", "Segoe UI Symbol"),
            "arrow" => ("\u2197", "Segoe UI Symbol"),
            "line" => ("\u2571", "Segoe UI Symbol"),
            "freedraw" => ("\uE76D", "Segoe Fluent Icons"),
            "text" => ("\uE8D2", "Segoe Fluent Icons"),
            "image" => ("\uE91B", "Segoe Fluent Icons"),
            "eraser" => ("\uE75C", "Segoe Fluent Icons"),
            "laser" => ("\uE7E6", "Segoe Fluent Icons"),
            "hand" => ("\uE765", "Segoe Fluent Icons"),
            "frame" => ("\uE7FB", "Segoe Fluent Icons"),
            "lasso" => ("\uEA3A", "Segoe Fluent Icons"),
            "embeddable" => ("\uE774", "Segoe Fluent Icons"),
            "magicframe" => ("\uE945", "Segoe Fluent Icons"),
            _ => ("\uE7C9", "Segoe Fluent Icons"),
        };
        DenseToolPickerIcon.Glyph = glyph;
        DenseToolPickerIcon.FontFamily = new FontFamily(fontFamily);
    }

    private void NewFolderButton_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.StatusText = "Folder creation will be connected with the Windows file library next.";
        ShowPage(MainPage.FileHome);
    }

    private void ThemeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not ComboBox { SelectedItem: ComboBoxItem { Tag: string theme } })
        {
            return;
        }

        selectedTheme = theme;
        RootGrid.RequestedTheme = theme switch
        {
            "light" => ElementTheme.Light,
            "dark" => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };

        SyncCanvasTheme();
    }

    private void RootGrid_ActualThemeChanged(FrameworkElement sender, object args)
    {
        if (selectedTheme == "system")
        {
            SyncCanvasTheme();
        }
    }

    private void SyncCanvasTheme()
    {
        if (canvasHost is null || !ViewModel.IsCanvasReady)
        {
            return;
        }

        string effectiveTheme = selectedTheme switch
        {
            "light" => "light",
            "dark" => "dark",
            _ => RootGrid.ActualTheme == ElementTheme.Dark ? "dark" : "light",
        };

        canvasHost.Send(BridgeMessage.Create(
            BridgeEvents.SetTheme,
            new { theme = effectiveTheme }));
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
        ViewModel.DocumentName = Path.GetFileNameWithoutExtension(path);
        ViewModel.AddOrPromoteRecentDocument(path);
        RefreshRecentDocumentNavigationItems();
        ViewModel.IsDirty = false;
        ViewModel.StatusText = "Document opened";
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

    private void ShowPage(MainPage page)
    {
        currentPage = page;
        HomePage.Visibility = page == MainPage.Home ? Visibility.Visible : Visibility.Collapsed;
        FileHomePage.Visibility = page == MainPage.FileHome ? Visibility.Visible : Visibility.Collapsed;
        CollaborationPage.Visibility = page == MainPage.Collaboration
            ? Visibility.Visible
            : Visibility.Collapsed;
        SettingsPage.Visibility = page == MainPage.Settings
            ? Visibility.Visible
            : Visibility.Collapsed;
        CanvasPage.Visibility = page == MainPage.Canvas ? Visibility.Visible : Visibility.Collapsed;
        CanvasToolbar.Visibility = page == MainPage.Canvas ? Visibility.Visible : Visibility.Collapsed;
        CollaborationEntranceStoryboard.Stop();
        if (page == MainPage.Collaboration)
        {
            CollaborationEntranceStoryboard.Begin();
        }

        ShellNavigationView.SelectedItem = page switch
        {
            MainPage.Home => HomeNavigationItem,
            MainPage.FileHome => DefaultFilesNavigationItem,
            MainPage.Canvas when currentDocumentPath is not null &&
                documentNavigationItems.TryGetValue(
                    currentDocumentPath,
                    out NavigationViewItem? documentItem) => documentItem,
            MainPage.Canvas => DefaultFilesNavigationItem,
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
