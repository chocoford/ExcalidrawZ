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
    private readonly ObservableCollection<FileHistoryItem> items = [];
    private readonly Queue<FileHistoryItem> previews = [];
    private readonly HashSet<Guid> requested = [];
    public event EventHandler<FileHistoryItem>? ItemInvoked;
    public event EventHandler? PreviewsRequested;

    public FileHistoryPanel()
    {
        InitializeComponent();
        HistoryList.ItemsSource = items;
    }

    public FrameworkElement? ContainerFor(FileHistoryItem item) => HistoryList.ContainerFromItem(item) as FrameworkElement;
    public FileHistoryItem? TakePreview() => previews.TryDequeue(out var item) ? item : null;
    public void SetBusy(bool busy) => HistoryList.IsEnabled = !busy;
    public void ShowError(string message) { ErrorBar.Message = message; ErrorBar.IsOpen = true; }

    public void SetLoading()
    {
        LoadingRing.IsActive = true;
        LoadingRing.Visibility = Visibility.Visible;
        EmptyState.Visibility = Visibility.Collapsed;
        HistoryList.Visibility = Visibility.Collapsed;
    }

    public void SetCheckpoints(IReadOnlyList<FileHistoryCheckpoint> checkpoints, bool hasFile, bool resetPreviews = false)
    {
        Dictionary<Guid, BitmapImage?> cached = resetPreviews ? [] : items.ToDictionary(item => item.Checkpoint.ContentId, item => item.Preview);
        items.Clear();
        previews.Clear();
        requested.Clear();
        foreach (var checkpoint in checkpoints)
            items.Add(new(checkpoint) { Preview = cached.GetValueOrDefault(checkpoint.ContentId) });
        ErrorBar.IsOpen = false;
        LoadingRing.IsActive = false;
        LoadingRing.Visibility = Visibility.Collapsed;
        EmptyText.Text = hasFile ? AppText.Get("NoCheckpointsYet_9777947") : AppText.Get("OpenADrawingToView_a0b20b1");
        EmptyState.Visibility = checkpoints.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        HistoryList.Visibility = checkpoints.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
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
    public string Title => Checkpoint.DisplayTitle;
    public string Date => Checkpoint.UpdatedAt.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
    public string Details => $"{Checkpoint.ElementCount} elements \u00b7 {FormatBytes(Checkpoint.ByteCount)}";
    public string Badge => Checkpoint.Source switch
    {
        FileCheckpointSource.AiPost => "AI",
        FileCheckpointSource.McpPost => "MCP",
        FileCheckpointSource.RestorePost => "Restore",
        _ => string.Empty,
    };
    public Visibility BadgeVisibility => Badge.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public BitmapImage? Preview { get => preview; set => SetProperty(ref preview, value); }
    private static string FormatBytes(long bytes) => bytes >= 1024 * 1024 ? $"{bytes / (1024d * 1024):0.0} MB" : bytes >= 1024 ? $"{bytes / 1024d:0.0} KB" : $"{bytes} B";
}
