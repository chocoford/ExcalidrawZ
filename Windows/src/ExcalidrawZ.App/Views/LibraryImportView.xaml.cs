using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using ExcalidrawZ.Domain.Libraries;
using ExcalidrawZ.Storage.Libraries;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace ExcalidrawZ.App.Views;

public sealed partial class LibraryImportView : UserControl
{
    private LibraryImportSelection selection = new([]);
    private Dictionary<Guid, CanvasLibrary> sources = [];
    private IReadOnlyList<LibraryImportGroup> groups = [];
    private readonly CollectionViewSource source;
    private readonly Queue<LibraryImportItem> previewQueue = [];
    private readonly HashSet<string> previewRequests = [];
    private int columns;
    private bool isDownloading;

    public event EventHandler? ImportRequested;
    public event EventHandler? CancelRequested;
    public event EventHandler? PreviewsRequested;
    public event EventHandler? RetryDownloadRequested;

    public LibraryImportView() : this([], "light") { }

    public LibraryImportView(IReadOnlyList<CanvasLibrary> libraries, string canvasTheme)
    {
        source = new() { IsSourceGrouped = true, ItemsPath = new PropertyPath(nameof(LibraryImportGroup.Rows)) };
        InitializeComponent();
        SetLibraries(libraries, canvasTheme);
    }

    public void SetLibraries(IReadOnlyList<CanvasLibrary> libraries, string canvasTheme)
    {
        isDownloading = false;
        sources = libraries.ToDictionary(library => library.Id);
        selection = new(libraries);
        groups = libraries.Select(library => new LibraryImportGroup(library, canvasTheme)).ToArray();
        previewQueue.Clear();
        previewRequests.Clear();
        columns = 0;
        source.Source = groups;
        ImportItemsList.ItemsSource = source.View;
        ImportItemsList.Visibility = Visibility.Visible;
        DownloadState.Visibility = Visibility.Collapsed;
        SelectAllBox.Visibility = Visibility.Visible;
        ArrangeImportItems(ImportItemsList.ActualWidth);
        RefreshSelection();
    }

    public void BeginDownload(Uri uri)
    {
        isDownloading = true;
        ImportItemsList.Visibility = Visibility.Collapsed;
        SelectAllBox.Visibility = Visibility.Collapsed;
        DownloadState.Visibility = Visibility.Visible;
        DownloadTitle.Text = AppText.Get("DownloadingLibrary_57c4079");
        DownloadName.Text = Uri.UnescapeDataString(Path.GetFileName(uri.AbsolutePath));
        DownloadProgressBar.Visibility = Visibility.Visible;
        DownloadProgressBar.IsIndeterminate = true;
        DownloadProgressBar.Value = 0;
        DownloadDetail.Visibility = Visibility.Visible;
        DownloadDetail.Text = AppText.Get("Connecting_5f04ae9");
        DownloadError.IsOpen = false;
        RetryDownloadButton.Visibility = Visibility.Collapsed;
        SelectionCountText.Text = string.Empty;
        ImportButton.IsEnabled = false;
    }

    public void UpdateDownloadProgress(LibraryDownloadProgress progress)
    {
        if (!isDownloading) return;
        DownloadTitle.Text = progress.IsDownloaded ? AppText.Get("PreparingLibrary_656771c") : AppText.Get("DownloadingLibrary_57c4079");
        DownloadProgressBar.IsIndeterminate = progress.IsDownloaded || progress.Percentage is null;
        DownloadProgressBar.Value = progress.Percentage ?? 0;
        DownloadDetail.Text = progress.TotalBytes is > 0
            ? $"{FormatBytes(progress.BytesReceived)} / {FormatBytes(progress.TotalBytes.Value)} ({progress.Percentage:0}%)"
            : AppText.Format("Downloaded_e2366a3", FormatBytes(progress.BytesReceived));
    }

    public void ShowDownloadError(string message)
    {
        isDownloading = false;
        DownloadTitle.Text = AppText.Get("CouldNotLoadLibrary_79bd0d7");
        DownloadProgressBar.Visibility = Visibility.Collapsed;
        DownloadDetail.Visibility = Visibility.Collapsed;
        DownloadError.Message = message;
        DownloadError.IsOpen = true;
        RetryDownloadButton.Visibility = Visibility.Visible;
    }

    private static string FormatBytes(long bytes) => bytes >= 1024 * 1024
        ? $"{bytes / (1024d * 1024):0.0} MB" : bytes >= 1024 ? $"{bytes / 1024d:0} KB" : $"{bytes} B";

    public IReadOnlyList<CanvasLibraryImport> SelectedImports => selection.GetSelectedLibraries()
        .Select(library => new CanvasLibraryImport(sources[library.Id], library)).ToArray();
    public LibraryImportItem? TakePreview() => previewQueue.TryDequeue(out var item) ? item : null;

    private void RefreshSelection()
    {
        SelectAllBox.IsChecked = selection.AllSelected;
        SelectAllBox.IsEnabled = selection.TotalCount > 0;
        SelectionCountText.Text = AppText.Format("Selected_acc5536", selection.Count);
        ImportButton.IsEnabled = selection.Count > 0;
        foreach (LibraryImportGroup group in groups)
        {
            group.IsSelected = selection.GetLibrarySelectionState(group.Id);
            foreach (LibraryImportItem item in group.Items) item.IsSelected = selection.IsSelected(group.Id, item.Reference.Item.Id);
        }
    }

    private void SelectAllBox_Click(object sender, RoutedEventArgs e)
    {
        selection.SelectAll(selection.AllSelected != true);
        RefreshSelection();
    }

    private void GroupSelectAllBox_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: LibraryImportGroup group }) return;
        selection.SelectLibrary(group.Id, selection.GetLibrarySelectionState(group.Id) != true);
        RefreshSelection();
    }

    private void ImportItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton { Tag: LibraryImportItem item }) return;
        selection.SelectItem(item.Reference.Collection.Id, item.Reference.Item.Id,
            !selection.IsSelected(item.Reference.Collection.Id, item.Reference.Item.Id));
        RefreshSelection();
    }

    private void ImportButton_Click(object sender, RoutedEventArgs e) => ImportRequested?.Invoke(this, EventArgs.Empty);
    private void CancelButton_Click(object sender, RoutedEventArgs e) => CancelRequested?.Invoke(this, EventArgs.Empty);
    private void RetryDownloadButton_Click(object sender, RoutedEventArgs e) => RetryDownloadRequested?.Invoke(this, EventArgs.Empty);

    private void ImportItemsList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue || args.Item is not LibraryImportRow row) return;
        foreach (LibraryImportItem item in row.Items)
            if (previewRequests.Add(item.Reference.Key)) previewQueue.Enqueue(item);
        PreviewsRequested?.Invoke(this, EventArgs.Empty);
    }

    private void ImportItemsList_SizeChanged(object sender, SizeChangedEventArgs e) => ArrangeImportItems(e.NewSize.Width);

    private void ArrangeImportItems(double width)
    {
        double available = Math.Max(1, width - 16);
        int nextColumns = available >= 600 ? 3 : available >= 400 ? 2 : 1;
        foreach (LibraryImportGroup group in groups)
        {
            group.HeaderWidth = available;
            foreach (LibraryImportItem item in group.Items) item.Width = Math.Max(1, available / nextColumns - 8);
            if (columns != nextColumns)
            {
                group.Rows.Clear();
                foreach (var row in group.Items.Chunk(nextColumns)) group.Rows.Add(new(row));
            }
        }
        columns = nextColumns;
        bool narrow = width < 520;
        Grid.SetRow(SelectAllBox, narrow ? 1 : 0);
        Grid.SetColumn(SelectAllBox, narrow ? 0 : 2);
        Grid.SetColumnSpan(SelectAllBox, narrow ? 3 : 1);
        Grid.SetColumn(ImportTitle, narrow ? 0 : 1);
        Grid.SetColumnSpan(ImportTitle, narrow ? 3 : 1);
    }
}

public sealed class LibraryImportRow(IReadOnlyList<LibraryImportItem> items)
{
    public IReadOnlyList<LibraryImportItem> Items { get; } = items;
}

[Bindable]
public sealed class LibraryImportGroup : ObservableObject
{
    private bool? isSelected;
    private double headerWidth;
    public Guid Id { get; }
    public string Name { get; }
    public string CountText => $"{Items.Count} items";
    public IReadOnlyList<LibraryImportItem> Items { get; }
    public ObservableCollection<LibraryImportRow> Rows { get; } = [];
    public bool? IsSelected { get => isSelected; set => SetProperty(ref isSelected, value); }
    public double HeaderWidth { get => headerWidth; set => SetProperty(ref headerWidth, value); }

    public LibraryImportGroup(CanvasLibrary library, string canvasTheme)
    {
        Id = library.Id;
        Name = library.Name;
        Items = library.Document.Items.Select(item => new LibraryImportItem(new(library, item), canvasTheme)).ToArray();
    }
}

public sealed class LibraryImportItem : ObservableObject
{
    private static readonly Brush SelectedBrush = new SolidColorBrush(Microsoft.UI.Colors.ForestGreen);
    private static readonly Brush TransparentBrush = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
    private static readonly Brush WhiteBrush = new SolidColorBrush(Microsoft.UI.Colors.White);
    private bool? isSelected;
    private double width;
    private BitmapImage? preview;
    private bool isPreviewLoading = true;

    public CanvasLibraryItemReference Reference { get; }
    public string Name => Reference.Item.Name;
    public string CreatedText { get; }
    public Brush PreviewBackground { get; }
    public double Width { get => width; set => SetProperty(ref width, value); }
    public BitmapImage? Preview => preview;
    public bool IsPreviewLoading => isPreviewLoading;
    public Visibility LoadingVisibility => isPreviewLoading ? Visibility.Visible : Visibility.Collapsed;
    public Visibility FallbackVisibility => !isPreviewLoading && preview is null ? Visibility.Visible : Visibility.Collapsed;
    public Brush SelectionBackground => isSelected == true ? SelectedBrush : TransparentBrush;
    public Brush SelectionBorder => isSelected == true ? SelectedBrush : (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"];
    public Brush SelectionForeground => isSelected == true ? WhiteBrush : (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"];
    public bool? IsSelected
    {
        get => isSelected;
        set
        {
            if (!SetProperty(ref isSelected, value)) return;
            OnPropertyChanged(nameof(SelectionBackground));
            OnPropertyChanged(nameof(SelectionBorder));
            OnPropertyChanged(nameof(SelectionForeground));
        }
    }

    public LibraryImportItem(CanvasLibraryItemReference reference, string canvasTheme)
    {
        Reference = reference;
        PreviewBackground = new SolidColorBrush(canvasTheme == "dark" ? Windows.UI.Color.FromArgb(255, 18, 18, 18) : Microsoft.UI.Colors.White);
        if (reference.Item.Root.TryGetProperty("created", out JsonElement created) && created.ValueKind == JsonValueKind.Number && created.TryGetInt64(out long milliseconds))
        {
            try { CreatedText = DateTimeOffset.FromUnixTimeMilliseconds(milliseconds).ToLocalTime().ToString("d", CultureInfo.CurrentCulture); }
            catch (ArgumentOutOfRangeException) { CreatedText = string.Empty; }
        }
        else CreatedText = string.Empty;
    }

    public void CompletePreview(BitmapImage? image)
    {
        preview = image;
        isPreviewLoading = false;
        OnPropertyChanged(nameof(Preview));
        OnPropertyChanged(nameof(IsPreviewLoading));
        OnPropertyChanged(nameof(LoadingVisibility));
        OnPropertyChanged(nameof(FallbackVisibility));
    }
}
