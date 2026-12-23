using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using ExcalidrawZ.Domain.Documents;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;

namespace ExcalidrawZ.App.Views;

public sealed partial class FileHistoryPanel : UserControl
{
    private const int PreviewCacheLimit = 240;
    private readonly ObservableCollection<FileHistoryItem> items = [];
    private readonly Queue<FileHistoryItem> previews = [];
    private readonly HashSet<Guid> requested = [];
    private readonly OrderedDictionary<(Guid ContentId, string Theme), BitmapImage> previewCache = [];
    private string previewTheme = string.Empty;
    public event EventHandler<FileHistoryItem>? ItemInvoked;
    public event EventHandler? PreviewsRequested;

    public FileHistoryPanel()
    {
        InitializeComponent();
        HistoryList.ItemsSource = items;
    }

    public FrameworkElement? ContainerFor(FileHistoryItem item) => HistoryList.ContainerFromItem(item) as FrameworkElement;
    public (FileHistoryItem Item, string Theme)? TakePreview()
    {
        while (previews.TryDequeue(out var item))
        {
            if (item.Preview is null) return (item, previewTheme);
        }
        return null;
    }
    public void SetBusy(bool busy) => HistoryList.IsEnabled = !busy;
    public void ShowError(string message) { ErrorBar.Message = message; ErrorBar.IsOpen = true; }

    public void SetLoading()
    {
        LoadingRing.IsActive = true;
        LoadingRing.Visibility = Visibility.Visible;
        EmptyState.Visibility = Visibility.Collapsed;
        HistoryList.Visibility = Visibility.Collapsed;
    }

    public void SetCheckpoints(IReadOnlyList<FileHistoryCheckpoint> checkpoints, bool hasFile, string theme)
    {
        if (theme != previewTheme || !items.Select(item => item.Checkpoint).SequenceEqual(checkpoints))
        {
            previewTheme = theme;
            items.Clear();
            previews.Clear();
            requested.Clear();
            foreach (var checkpoint in checkpoints)
            {
                previewCache.Remove((checkpoint.ContentId, theme), out BitmapImage? cached);
                if (cached is not null) previewCache.Add((checkpoint.ContentId, theme), cached);
                items.Add(new(checkpoint) { Preview = cached });
            }
        }
        ErrorBar.IsOpen = false;
        LoadingRing.IsActive = false;
        LoadingRing.Visibility = Visibility.Collapsed;
        EmptyText.Text = hasFile ? AppText.Get("NoCheckpointsYet_9777947") : AppText.Get("OpenADrawingToView_a0b20b1");
        EmptyState.Visibility = checkpoints.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        HistoryList.Visibility = checkpoints.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    public void SetPreview(Guid contentId, string theme, BitmapImage image)
    {
        var key = (contentId, theme);
        previewCache.Remove(key);
        previewCache.Add(key, image);
        if (previewCache.Count > PreviewCacheLimit) previewCache.RemoveAt(0);

        if (theme == previewTheme && items.FirstOrDefault(item => item.Checkpoint.ContentId == contentId) is { } row)
            row.Preview = image;
    }

    public void ClearPreviews()
    {
        previewCache.Clear();
        previews.Clear();
        requested.Clear();
        foreach (var item in items) item.Preview = null;
    }

    private void HistoryList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is FileHistoryItem item) ItemInvoked?.Invoke(this, item);
    }

    private void HistoryList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue || args.Item is not FileHistoryItem item || item.Preview is not null || !requested.Add(item.Checkpoint.ContentId)) return;
        previews.Enqueue(item);
        PreviewsRequested?.Invoke(this, EventArgs.Empty);
    }
}

public sealed class FileHistoryItem(FileHistoryCheckpoint checkpoint) : ObservableObject
{
    private BitmapImage? preview;
    public FileHistoryCheckpoint Checkpoint { get; } = checkpoint;
    public string Title => !string.IsNullOrWhiteSpace(Checkpoint.Description)
        ? Checkpoint.Description.Trim()
        : AppText.Get(Checkpoint.Source switch
        {
            FileCheckpointSource.AiPost => "FileHistoryAiCheckpoint",
            FileCheckpointSource.McpPost => "FileHistoryMcpCheckpoint",
            FileCheckpointSource.RestorePost => "FileHistoryRestoreCheckpoint",
            _ => "FileHistoryRegularCheckpoint",
        });
    public string Date => Checkpoint.UpdatedAt.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
    public string Details => AppText.Format("FileHistoryCheckpointDetails", Checkpoint.ElementCount, FormatBytes(Checkpoint.ByteCount));
    public string Badge => Checkpoint.Source switch
    {
        FileCheckpointSource.AiPost => "AI",
        FileCheckpointSource.McpPost => "MCP",
        FileCheckpointSource.RestorePost => AppText.Get("Restore_a76e13b"),
        _ => string.Empty,
    };
    public Visibility IntegrationBadgeVisibility =>
        Checkpoint.Source is FileCheckpointSource.AiPost or FileCheckpointSource.McpPost ? Visibility.Visible : Visibility.Collapsed;
    public Visibility RestoreBadgeVisibility =>
        Checkpoint.Source == FileCheckpointSource.RestorePost ? Visibility.Visible : Visibility.Collapsed;
    public BitmapImage? Preview { get => preview; set => SetProperty(ref preview, value); }
    private static string FormatBytes(long bytes) => bytes >= 1024 * 1024 ? $"{bytes / (1024d * 1024):0.0} MB" : bytes >= 1024 ? $"{bytes / 1024d:0.0} KB" : $"{bytes} B";
}
