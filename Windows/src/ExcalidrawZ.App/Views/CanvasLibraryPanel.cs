using System.Text.Json;
using ExcalidrawZ.Domain.Libraries;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Storage;

namespace ExcalidrawZ.App.Views;

public sealed record CanvasLibraryItemReference(CanvasLibrary Collection, ExcalidrawLibraryItem Item)
{
    public string Key => $"{Collection.Id:N}:{Item.Id}";
}

public sealed class CanvasLibraryPanel : UserControl
{
    private sealed record TilePresentation(Grid DragSurface, Border Badge, FontIcon Checkmark);

    public const string DragFormat = "ExcalidrawZ.LibraryItem";
    private readonly Grid root = new() { RowSpacing = 8 };
    private readonly TextBox search = new() { PlaceholderText = AppText.Get("SearchLibraryItems_69a1a24"), Margin = new Thickness(12, 8, 12, 0) };
    private readonly StackPanel sections = new() { Spacing = 12, Padding = new Thickness(12, 0, 12, 16) };
    private readonly TextBlock count = new() { Margin = new Thickness(12, 0, 12, 8) };
    private readonly ScrollViewer scroll;
    private readonly InfoBar error = new() { Severity = InfoBarSeverity.Error, IsClosable = true, Margin = new Thickness(12, 0, 12, 0) };
    private readonly Dictionary<string, Image> images = [];
    private readonly Dictionary<string, ImageSource> previews = [];
    private readonly Dictionary<string, TilePresentation> tilePresentations = [];
    private readonly HashSet<string> selected = [];
    private readonly HashSet<Guid> collapsed = [];
    private IReadOnlyList<CanvasLibrary> libraries = [];
    private bool selectionMode;
    private string theme = "light";

    public event EventHandler? ImportRequested;
    public event EventHandler? BrowseRequested;
    public event EventHandler? SelectionChanged;
    public event EventHandler? PreviewsRequested;
    public event EventHandler<CanvasLibraryItemReference>? ItemInvoked;
    public event EventHandler<CanvasLibraryItemReference>? ItemDragStarted;
    public event EventHandler? ItemDragCompleted;
    public event EventHandler<IReadOnlyList<string>>? FilesDropped;
    public Func<CanvasLibraryItemReference, MenuFlyout>? ItemMenuFactory { get; set; }
    public Func<CanvasLibrary, MenuFlyout>? SectionMenuFactory { get; set; }
    public Func<bool>? CanStartItemDrag { get; set; }

    public bool IsSelecting => selectionMode;
    public IReadOnlyList<CanvasLibraryItemReference> Items => libraries.SelectMany(library =>
        library.Document.Items.Select(item => new CanvasLibraryItemReference(library, item))).ToArray();
    public IReadOnlyList<CanvasLibraryItemReference> SelectedItems => Items.Where(item => selected.Contains(item.Key)).ToArray();
    public IReadOnlyList<CanvasLibraryItemReference> MissingPreviews => Items.Where(item =>
        images.ContainsKey(item.Key) && !previews.ContainsKey(item.Key)).ToArray();

    public CanvasLibraryPanel()
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.Children.Add(search);
        Grid.SetRow(error, 1);
        root.Children.Add(error);
        scroll = new()
        {
            Content = sections, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalScrollMode = ScrollMode.Disabled,
        };
        Grid.SetRow(scroll, 2);
        root.Children.Add(scroll);
        Grid.SetRow(count, 3);
        root.Children.Add(count);
        Content = root;
        search.TextChanged += (_, _) => Rebuild();
        AllowDrop = true;
        DragOver += (_, args) =>
        {
            if (args.DataView.Contains(StandardDataFormats.StorageItems))
            {
                args.AcceptedOperation = DataPackageOperation.Copy;
                args.Handled = true;
            }
        };
        Drop += async (_, args) =>
        {
            if (!args.DataView.Contains(StandardDataFormats.StorageItems)) return;
            args.Handled = true;
            var deferral = args.GetDeferral();
            try
            {
                var files = await args.DataView.GetStorageItemsAsync();
                string[] paths = files.OfType<StorageFile>().Where(file =>
                    file.FileType.Equals(".excalidrawlib", StringComparison.OrdinalIgnoreCase)).Select(file => file.Path).ToArray();
                if (paths.Length > 0) FilesDropped?.Invoke(this, paths);
            }
            catch (Exception exception) { ShowError(exception.Message); }
            finally { deferral.Complete(); }
        };
        Rebuild();
    }

    public void SetLibraries(IReadOnlyList<CanvasLibrary> value)
    {
        var previous = libraries.ToDictionary(library => library.Id);
        HashSet<Guid> revised = value.Where(library => previous.TryGetValue(library.Id, out var old) &&
            !JsonElement.DeepEquals(old.Document.Root, library.Document.Root)).Select(library => library.Id).ToHashSet();
        libraries = value;
        var items = Items.ToArray();
        HashSet<string> keys = items.Select(item => item.Key).ToHashSet(StringComparer.Ordinal);
        selected.RemoveWhere(key => !keys.Contains(key));
        foreach (string key in previews.Keys.Where(key => !keys.Contains(key)).ToArray()) previews.Remove(key);
        foreach (var item in items.Where(item => revised.Contains(item.Collection.Id))) previews.Remove(item.Key);
        if (libraries.Count == 0) selectionMode = false;
        Rebuild();
    }

    public void SetTheme(string value)
    {
        if (theme == value) return;
        theme = value;
        previews.Clear();
        Rebuild();
    }

    public void ToggleSelection()
    {
        selectionMode = !selectionMode;
        selected.Clear();
        UpdateSelectionPresentation();
    }

    public void EndSelection()
    {
        selectionMode = false;
        selected.Clear();
        UpdateSelectionPresentation();
    }

    public void SetPreview(string key, ImageSource preview)
    {
        previews[key] = preview;
        if (images.TryGetValue(key, out Image? image)) image.Source = preview;
    }

    public void ShowError(string message) { error.Message = message; error.IsOpen = true; }

    private void Rebuild()
    {
        sections.Children.Clear();
        images.Clear();
        tilePresentations.Clear();
        if (libraries.Count == 0)
        {
            search.Visibility = Visibility.Collapsed;
            scroll.VerticalContentAlignment = VerticalAlignment.Center;
            StackPanel empty = new() { Spacing = 16, Margin = new Thickness(8), HorizontalAlignment = HorizontalAlignment.Center };
            empty.Children.Add(new FontIcon { Glyph = "\uE8F1", FontSize = 40 });
            empty.Children.Add(new TextBlock { Text = AppText.Get("NoLibraryItems_bd2f62e"), TextAlignment = TextAlignment.Center, FontSize = 20 });
            Button import = new() { Content = AppText.Get("ImportLibrary_09691e9"), HorizontalAlignment = HorizontalAlignment.Center };
            import.Click += (_, _) => ImportRequested?.Invoke(this, EventArgs.Empty);
            empty.Children.Add(import);
            HyperlinkButton browse = new() { Content = AppText.Get("BrowseExcalidrawLibraries_ea7cd3a"), HorizontalAlignment = HorizontalAlignment.Center };
            browse.Click += (_, _) => BrowseRequested?.Invoke(this, EventArgs.Empty);
            empty.Children.Add(browse);
            sections.Children.Add(empty);
        }
        else
        {
            scroll.VerticalContentAlignment = VerticalAlignment.Top;
            search.Visibility = Visibility.Visible;
            string query = search.Text.Trim();
            foreach (CanvasLibrary library in libraries)
            {
                ExcalidrawLibraryItem[] matches = library.Document.Items.Where(item =>
                    query.Length == 0 || item.Name.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (matches.Length == 0) continue;
                Grid header = new() { ColumnSpacing = 8 };
                header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                header.Children.Add(new TextBlock { Text = library.Name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
                Button options = new() { Content = new FontIcon { Glyph = "\uE712", FontSize = 14 }, Padding = new Thickness(4), MinWidth = 24 };
                AutomationProperties.SetName(options, AppText.Format("Options_eb67916", library.Name));
                ToolTipService.SetToolTip(options, AppText.Get("LibraryOptions_d7cd251"));
                options.Click += (_, _) => SectionMenuFactory?.Invoke(library).ShowAt(options);
                Grid.SetColumn(options, 1);
                header.Children.Add(options);
                Grid tiles = new() { ColumnSpacing = 8, RowSpacing = 8, Margin = new Thickness(0, 8, 0, 0) };
                for (int column = 0; column < 3; column++) tiles.ColumnDefinitions.Add(new ColumnDefinition());
                for (int row = 0; row < (matches.Length + 2) / 3; row++) tiles.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                for (int index = 0; index < matches.Length; index++)
                {
                    CanvasLibraryItemReference reference = new(library, matches[index]);
                    Button tile = CreateTile(reference);
                    Grid.SetRow(tile, index / 3);
                    Grid.SetColumn(tile, index % 3);
                    tiles.Children.Add(tile);
                }
                Expander section = new()
                {
                    Header = header, Content = tiles, HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch, IsExpanded = query.Length > 0 || !collapsed.Contains(library.Id),
                };
                section.Resources["ExpanderChevronMargin"] = new Thickness(4, 0, 8, 0);
                section.Expanding += (_, _) => collapsed.Remove(library.Id);
                section.Collapsed += (_, _) => collapsed.Add(library.Id);
                sections.Children.Add(section);
            }
            if (sections.Children.Count == 0) sections.Children.Add(new TextBlock { Text = AppText.Get("NoMatchingLibraryItems_6bf21ef"), TextWrapping = TextWrapping.Wrap });
        }
        UpdateSelectionSummary();
        PreviewsRequested?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateSelectionPresentation()
    {
        foreach (var pair in tilePresentations) UpdateTileSelection(pair.Key, pair.Value);
        UpdateSelectionSummary();
    }

    private void UpdateTileSelection(string key, TilePresentation tile)
    {
        bool isSelected = selected.Contains(key);
        tile.DragSurface.CanDrag = !selectionMode;
        tile.Badge.Visibility = selectionMode ? Visibility.Visible : Visibility.Collapsed;
        tile.Badge.Background = isSelected ? (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"] : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        tile.Checkmark.Visibility = isSelected ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateSelectionSummary()
    {
        count.Text = selectionMode ? AppText.Format("Selected_acc5536", selected.Count) : AppText.Format("Items_07726fb", Items.Count);
        count.Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private Button CreateTile(CanvasLibraryItemReference reference)
    {
        Grid content = new() { Height = 80, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        Image image = new() { Margin = new Thickness(6), Stretch = Stretch.Uniform, IsHitTestVisible = false };
        images[reference.Key] = image;
        if (previews.TryGetValue(reference.Key, out ImageSource? preview)) image.Source = preview;
        content.Children.Add(image);
        FontIcon checkmark = new() { Glyph = "\uE73E", FontSize = 10 };
        Border badge = new()
        {
            Width = 18, Height = 18, CornerRadius = new CornerRadius(9), Margin = new Thickness(4), BorderThickness = new Thickness(1),
            BorderBrush = (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"],
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            IsHitTestVisible = false, Child = checkmark,
        };
        content.Children.Add(badge);
        Brush tileBackground = new SolidColorBrush(theme == "dark" ? Windows.UI.Color.FromArgb(255, 18, 18, 18) : Microsoft.UI.Colors.White);
        Brush activeBorder = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];
        Button button = new()
        {
            Content = content, Padding = new Thickness(0), CornerRadius = new CornerRadius(6),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = tileBackground,
        };
        button.Resources["ButtonBackgroundPointerOver"] = tileBackground;
        button.Resources["ButtonBackgroundPressed"] = tileBackground;
        button.Resources["ButtonBorderBrushPointerOver"] = activeBorder;
        button.Resources["ButtonBorderBrushPressed"] = activeBorder;
        TilePresentation tile = new(content, badge, checkmark);
        tilePresentations[reference.Key] = tile;
        UpdateTileSelection(reference.Key, tile);
        AutomationProperties.SetName(button, reference.Item.Name);
        ToolTipService.SetToolTip(button, reference.Item.Name);
        button.Click += (_, _) =>
        {
            if (!selectionMode) return;
            if (!selected.Add(reference.Key)) selected.Remove(reference.Key);
            UpdateTileSelection(reference.Key, tile);
            UpdateSelectionSummary();
        };
        button.AddHandler(DoubleTappedEvent, new DoubleTappedEventHandler((_, args) =>
        {
            if (!selectionMode) { args.Handled = true; ItemInvoked?.Invoke(this, reference); }
        }), true);
        button.KeyDown += (_, args) =>
        {
            if (!selectionMode && args.Key == Windows.System.VirtualKey.Enter)
            { args.Handled = true; ItemInvoked?.Invoke(this, reference); }
        };
        button.ContextRequested += (_, args) =>
        {
            if (selectionMode) return;
            args.Handled = true;
            ItemMenuFactory?.Invoke(reference).ShowAt(button);
        };
        // Keep ButtonBase from capturing the normal-mode press before the drag surface sees it.
        content.PointerPressed += (_, args) =>
        {
            if (selectionMode || !args.GetCurrentPoint(content).Properties.IsLeftButtonPressed) return;
            button.Focus(FocusState.Pointer);
            args.Handled = true;
        };
        SoftwareBitmap? dragPreview = null;
        void ReleaseDragPreview()
        {
            dragPreview?.Dispose();
            dragPreview = null;
            content.Opacity = 1;
        }
        content.DragStarting += async (_, args) =>
        {
            if (selectionMode || CanStartItemDrag?.Invoke() == false)
            {
                args.Cancel = true;
                return;
            }
            var deferral = args.GetDeferral();
            try
            {
                args.Data.Properties.Title = reference.Item.Name;
                args.Data.SetData(DragFormat, reference.Key);
                args.Data.RequestedOperation = DataPackageOperation.Copy;
                args.AllowedOperations = DataPackageOperation.Copy;
                ItemDragStarted?.Invoke(this, reference);
                try
                {
                    // Stream-backed covers need pixel content for the system drag visual.
                    var anchor = args.GetPosition(content);
                    RenderTargetBitmap snapshot = new();
                    await snapshot.RenderAsync(content);
                    var pixels = await snapshot.GetPixelsAsync();
                    dragPreview = SoftwareBitmap.CreateCopyFromBuffer(pixels, BitmapPixelFormat.Bgra8,
                        snapshot.PixelWidth, snapshot.PixelHeight, BitmapAlphaMode.Premultiplied);
                    args.DragUI.SetContentFromSoftwareBitmap(dragPreview, anchor);
                }
                catch (Exception exception)
                {
                    ReleaseDragPreview();
                    System.Diagnostics.Debug.WriteLine($"Could not render library drag cover: {exception.Message}");
                }
                if (selectionMode || CanStartItemDrag?.Invoke() == false)
                {
                    args.Cancel = true;
                    ReleaseDragPreview();
                    ItemDragCompleted?.Invoke(this, EventArgs.Empty);
                    return;
                }
                content.Opacity = 0.55;
            }
            catch (Exception exception)
            {
                args.Cancel = true;
                ReleaseDragPreview();
                ItemDragCompleted?.Invoke(this, EventArgs.Empty);
                ShowError(AppText.Format("CouldNotStartTheLibrary_50068f3", exception.Message));
            }
            finally { deferral.Complete(); }
        };
        content.DropCompleted += (_, _) =>
        {
            ReleaseDragPreview();
            ItemDragCompleted?.Invoke(this, EventArgs.Empty);
        };
        return button;
    }
}
