using ExcalidrawZ.Storage.Documents;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace ExcalidrawZ.App.Views;

public sealed record DrawingBrowserLocation(string Name, string Path);

public sealed record DrawingBrowserItem(DrawingBrowserEntry Entry)
{
    public string Name => Entry.Name;
    public string Glyph => Entry.IsDirectory ? "\uE8B7" : "\uE8A5";
}

public sealed partial class DrawingFileBrowserView : UserControl, IDisposable
{
    private readonly Func<DrawingBrowserEntry, Task> createRoom;
    private readonly CancellationTokenSource lifetime = new();
    private readonly Dictionary<string, NavigationViewItem> locationItems = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> loadedLocations = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DrawingBrowserLocation> roots = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? folderRead;
    private string? currentPath;
    private DrawingBrowserLocation? currentRoot;
    private long folderGeneration;
    private bool isDisposed;
    private string actionLabel = AppText.Get("CreateRoom_30abf96"),
        busyLabel = AppText.Get("DrawingBrowserCreating"),
        errorTitle = AppText.Get("CouldnTCreateTheRoom_04403f2");

    public DrawingFileBrowserView(
        IReadOnlyList<DrawingBrowserLocation> groups,
        IReadOnlyList<DrawingBrowserLocation> localFolders,
        Func<DrawingBrowserEntry, Task> createRoom)
    {
        this.createRoom = createRoom;
        InitializeComponent();
        Locations.MenuItems.Add(new NavigationViewItemHeader { Content = AppText.Get("MyFiles") });
        foreach (DrawingBrowserLocation group in groups) AddRoot(group);
        if (localFolders.Count > 0)
        {
            Locations.MenuItems.Add(new NavigationViewItemHeader { Content = AppText.Get("LocalFolders_fb5025d") });
            foreach (DrawingBrowserLocation folder in localFolders) AddRoot(folder);
        }
        CompactLocations.ItemsSource = groups.Concat(localFolders).ToArray();
    }

    public event EventHandler? CloseRequested;
    public event EventHandler? BrowseRequested;

    public void ConfigureAsFilePicker()
    {
        TitleLabel.Text = AppText.Get("SaveAnnotationToDrawing_f5c4450");
        SubtitleLabel.Text = AppText.Get("InsertTheAnnotationIntoAn_7f22be1");
        CreateButton.Content = actionLabel = AppText.Get("ActionSelect");
        busyLabel = AppText.Get("DrawingBrowserSelecting");
        errorTitle = AppText.Get("DrawingBrowserSelectFailed");
        BrowseButton.Visibility = Visibility.Visible;
    }

    private void Browse_Click(object sender, RoutedEventArgs args) { if (!IsCreating) BrowseRequested?.Invoke(this, EventArgs.Empty); }

    public bool IsCreating { get; private set; }

    public async Task InitializeAsync(string initialPath)
    {
        DrawingBrowserLocation? initial = roots.Values.FirstOrDefault(root => SamePath(root.Path, initialPath)) ?? roots.Values.FirstOrDefault();
        if (initial is null)
        {
            EmptyLabel.Text = AppText.Get("ThereAreNoFoldersAvailable_425a3cc");
            EmptyLabel.Visibility = Visibility.Visible;
            return;
        }
        await NavigateAsync(initial.Path, initial);
    }

    private void AddRoot(DrawingBrowserLocation root)
    {
        roots[root.Path] = root;
        Locations.MenuItems.Add(CreateLocationItem(root.Path, root.Name, root));
    }

    private NavigationViewItem CreateLocationItem(string path, string name, DrawingBrowserLocation root)
    {
        NavigationViewItem item = new()
        {
            Content = name,
            Tag = new BrowserFolder(path, root),
            Icon = new FontIcon { Glyph = "\uE8B7", FontSize = 14 },
            HasUnrealizedChildren = true,
        };
        locationItems[path] = item;
        return item;
    }

    private async Task NavigateAsync(string path, DrawingBrowserLocation root)
    {
        if (isDisposed || IsCreating) return;
        folderRead?.Cancel();
        folderRead?.Dispose();
        folderRead = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        CancellationToken token = folderRead.Token;
        long generation = ++folderGeneration;
        currentPath = path;
        currentRoot = root;
        CompactLocations.SelectedItem = root;
        FilesGrid.ItemsSource = null;
        EmptyLabel.Visibility = Visibility.Collapsed;
        ErrorBar.IsOpen = false;
        ErrorBar.Visibility = Visibility.Collapsed;
        LoadingRing.IsActive = true;
        LoadingRing.Visibility = Visibility.Visible;
        UpButton.IsEnabled = !SamePath(path, root.Path);
        LocationHeading.Text = SamePath(path, root.Path) ? root.Name : Path.GetFileName(path);
        ToolTipService.SetToolTip(LocationHeading, path);
        if (locationItems.TryGetValue(path, out NavigationViewItem? location)) Locations.SelectedItem = location;
        try
        {
            IReadOnlyList<DrawingBrowserEntry> entries = await DrawingFileBrowser.ReadFolderAsync(path, token);
            if (isDisposed || generation != folderGeneration) return;
            FilesGrid.ItemsSource = entries.Select(entry => new DrawingBrowserItem(entry)).ToArray();
            EmptyLabel.Text = AppText.Get("NoDrawingsInThisFolder_685d8d1");
            EmptyLabel.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (location is not null) PopulateChildren(location, entries, root);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception exception)
        {
            if (!isDisposed && generation == folderGeneration) ShowError(AppText.Get("CouldNotOpenFolder_8f6c587"), exception.Message);
        }
        finally
        {
            if (!isDisposed && generation == folderGeneration)
            {
                LoadingRing.IsActive = false;
                LoadingRing.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void PopulateChildren(NavigationViewItem parent, IReadOnlyList<DrawingBrowserEntry> entries, DrawingBrowserLocation root)
    {
        if (!loadedLocations.Add(((BrowserFolder)parent.Tag).Path)) return;
        foreach (DrawingBrowserEntry entry in entries.Where(entry => entry.IsDirectory))
            parent.MenuItems.Add(CreateLocationItem(entry.Path, entry.Name, root));
        parent.HasUnrealizedChildren = false;
    }

    private async void Location_Expanding(NavigationView sender, NavigationViewItemExpandingEventArgs args)
    {
        if (isDisposed || args.ExpandingItemContainer is not NavigationViewItem { Tag: BrowserFolder folder } item ||
            loadedLocations.Contains(folder.Path)) return;
        try
        {
            IReadOnlyList<DrawingBrowserEntry> entries = await DrawingFileBrowser.ReadFolderAsync(folder.Path, lifetime.Token);
            if (!isDisposed) PopulateChildren(item, entries, folder.Root);
        }
        catch (OperationCanceledException) when (isDisposed) { }
        catch (Exception exception) { if (!isDisposed) ShowError(AppText.Get("CouldNotOpenFolder_8f6c587"), exception.Message); }
    }

    private async void Location_Invoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.InvokedItemContainer is NavigationViewItem { Tag: BrowserFolder folder })
            await NavigateAsync(folder.Path, folder.Root);
    }

    private async void CompactLocation_Changed(object sender, SelectionChangedEventArgs args)
    {
        if (CompactLocations.SelectedItem is DrawingBrowserLocation root &&
            (currentPath is null || currentRoot != root)) await NavigateAsync(root.Path, root);
    }

    private async void Entry_Click(object sender, ItemClickEventArgs args)
    {
        if (args.ClickedItem is DrawingBrowserItem { Entry.IsDirectory: true } item && currentRoot is { } root)
            await NavigateAsync(item.Entry.Path, root);
    }

    private async void Up_Click(object sender, RoutedEventArgs args)
    {
        if (currentRoot is { } root && currentPath is { } path && !SamePath(path, root.Path) &&
            Path.GetDirectoryName(path) is { } parent) await NavigateAsync(parent, root);
    }

    private void File_SelectionChanged(object sender, SelectionChangedEventArgs args) => UpdateSelection();

    private void UpdateSelection()
    {
        DrawingBrowserItem? selected = FilesGrid.SelectedItem as DrawingBrowserItem;
        bool canCreate = selected is { Entry.IsDirectory: false } && !IsCreating;
        CreateButton.IsEnabled = canCreate;
        SelectionLabel.Text = selected is { Entry.IsDirectory: false } ? selected.Name : AppText.Get("SelectADrawing_5c20b74");
    }

    private async Task CreateAsync()
    {
        if (isDisposed || IsCreating || FilesGrid.SelectedItem is not DrawingBrowserItem { Entry.IsDirectory: false } selected) return;
        IsCreating = true;
        Locations.IsEnabled = CompactLocations.IsEnabled = FilesGrid.IsEnabled = false;
        CloseButton.IsEnabled = CancelButton.IsEnabled = UpButton.IsEnabled = false;
        BrowseButton.IsEnabled = false;
        CreateButton.Content = busyLabel;
        UpdateSelection();
        try
        {
            await createRoom(selected.Entry);
            if (!isDisposed) CloseRequested?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception exception) { if (!isDisposed) ShowError(errorTitle, exception.Message); }
        finally
        {
            IsCreating = false;
            if (!isDisposed)
            {
                Locations.IsEnabled = CompactLocations.IsEnabled = FilesGrid.IsEnabled = true;
                CloseButton.IsEnabled = CancelButton.IsEnabled = true;
                UpButton.IsEnabled = currentRoot is { } root && currentPath is { } path && !SamePath(path, root.Path);
                BrowseButton.IsEnabled = true;
                CreateButton.Content = actionLabel;
                UpdateSelection();
            }
        }
    }

    private async void Create_Click(object sender, RoutedEventArgs args) => await CreateAsync();

    private async void File_DoubleTapped(object sender, DoubleTappedRoutedEventArgs args)
    {
        if ((args.OriginalSource as FrameworkElement)?.DataContext is DrawingBrowserItem { Entry.IsDirectory: false } item &&
            ReferenceEquals(FilesGrid.SelectedItem, item))
        {
            args.Handled = true;
            await CreateAsync();
        }
    }

    private async void Create_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        await CreateAsync();
    }

    private void Close_Click(object sender, RoutedEventArgs args)
    {
        if (!IsCreating) CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private void Cancel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        if (!IsCreating) CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private void View_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        bool compact = args.NewSize.Width < 600;
        BrowserGrid.ColumnDefinitions[0].Width = new GridLength(compact ? 0 : 184);
        BrowserGrid.ColumnSpacing = compact ? 0 : 16;
        Locations.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        CompactLocations.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowError(string title, string message)
    {
        ErrorBar.Title = title;
        ErrorBar.Message = message;
        ErrorBar.Visibility = Visibility.Visible;
        ErrorBar.IsOpen = true;
    }

    private void Error_Closed(InfoBar sender, InfoBarClosedEventArgs args) => ErrorBar.Visibility = Visibility.Collapsed;

    private static bool SamePath(string first, string second) => string.Equals(first, second, StringComparison.OrdinalIgnoreCase);

    public void Dispose()
    {
        if (isDisposed) return;
        isDisposed = true;
        lifetime.Cancel();
        folderRead?.Cancel();
        folderRead?.Dispose();
        lifetime.Dispose();
    }

    private sealed record BrowserFolder(string Path, DrawingBrowserLocation Root);
}
