using System.Collections.Concurrent;
using ExcalidrawZ.App.ViewModels;
using ExcalidrawZ.App.Views;
using ExcalidrawZ.Storage.Cloud;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Windows.Networking.Connectivity;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private readonly Dictionary<string, CloudSyncStatusView> cloudAccountIndicators = [];
    private readonly ConcurrentDictionary<string, byte> cloudCacheAdditions = new(StringComparer.OrdinalIgnoreCase);
    private DispatcherQueueTimer? cloudStatusTimer;
    private int cloudStatusRefreshPending;
    private bool cloudNetworkSubscribed;

    private sealed class CloudProgress(Action<CloudSyncProgress> report) : IProgress<CloudSyncProgress>
    { public void Report(CloudSyncProgress value) => report(value); }

    private CloudSyncSession? CloudSessionForPath(string path) => cloudSyncSessions.Values.FirstOrDefault(session => IsPathInside(path, session.Synchronizer.CacheRoot));

    private CloudSyncProgress? CloudStatusForPath(string path, bool isFolder = false)
    {
        var session = CloudSessionForPath(path);
        if (session is null) return null;
        string relative = Path.GetRelativePath(session.Synchronizer.CacheRoot, path);
        var status = session.State.GetStatus(relative == "." ? "" : relative, isFolder,
            !isFolder && ViewModel.IsDirty && string.Equals(path, currentDocumentPath, StringComparison.OrdinalIgnoreCase));
        if (!isFolder && status.Phase == CloudSyncPhase.Queued && !File.Exists(path))
            status = status with { Direction = CloudSyncDirection.Download };
        return status;
    }

    private void QueueCloudUpload(string path, bool isFolder = false)
    {
        var session = CloudSessionForPath(path);
        if (session is null) return;
        string relative = Path.GetRelativePath(session.Synchronizer.CacheRoot, path);
        session.State.QueueUpload(relative == "." ? "" : relative, isFolder);
        session.NextWorkspaceSync = DateTimeOffset.MinValue;
        QueueCloudStatusRefresh();
    }

    private void QueueCloudStatusRefresh()
    {
        if (isDisposed || Interlocked.Exchange(ref cloudStatusRefreshPending, 1) != 0) return;
        if (!DispatcherQueue.TryEnqueue(() =>
        {
            if (isDisposed) { Interlocked.Exchange(ref cloudStatusRefreshPending, 0); return; }
            if (cloudStatusTimer is null)
            {
                cloudStatusTimer = DispatcherQueue.CreateTimer(); cloudStatusTimer.Interval = TimeSpan.FromMilliseconds(60);
                cloudStatusTimer.Tick += (_, _) =>
                {
                    cloudStatusTimer.Stop(); Interlocked.Exchange(ref cloudStatusRefreshPending, 0);
                    if (isDisposed) return;
                    RefreshCloudStatusPresentations();
                    if (cloudCacheAdditions.IsEmpty) return;
                    foreach (string path in cloudCacheAdditions.Keys)
                        if (cloudCacheAdditions.TryRemove(path, out _) && CloudSessionForPath(path) is not null)
                            pendingLinkedFolderChanges.Add(path);
                    _ = RefreshChangedLinkedFoldersAsync();
                };
            }
            cloudStatusTimer.Start();
        })) Interlocked.Exchange(ref cloudStatusRefreshPending, 0);
    }

    private void QueueCloudCacheAddition(string path)
    {
        if (isDisposed) return;
        cloudCacheAdditions.TryAdd(path, 0);
        QueueCloudStatusRefresh();
    }

    private void RefreshCloudStatusPresentations()
    {
        foreach (var document in ViewModel.RecentDocuments) document.CloudStatus = CloudStatusForPath(document.Path);
        foreach (var folder in ViewModel.GroupFolders) folder.CloudStatus = CloudStatusForPath(folder.Path, isFolder: true);
        RefreshLinkedFolderAvailability();
        CanvasCloudStatus.Status = currentPage == MainPage.Canvas && currentCollaborationRoom is null && currentDocumentPath is { } path ? CloudStatusForPath(path) : null;
        CanvasCloudStatusSurface.Visibility = CanvasCloudStatus.Visibility;
        foreach ((string id, var indicator) in cloudAccountIndicators)
            indicator.Status = cloudSyncSessions.TryGetValue(id, out var session) ? session.State.Summary : null;
        var active = isTemporaryFileHome ? null : CloudSessionForPath(activeGroupPath);
        var warning = active?.State.Warning;
        bool failed = warning is not null;
        bool retrying = failed && active?.Running.IsCompleted == false;
        FileHomeCloudRetryButton.Visibility = failed ? Visibility.Visible : Visibility.Collapsed;
        FileHomeCloudWarningText.Text = warning?.Message ?? AppText.Get("CouldnTSyncThisCloud_677bef3");
        FileHomeCloudRetryAction.Content = AppText.Get("Retry");
        FileHomeCloudRetryAction.IsEnabled = !retrying;
        FileHomeCloudRetryProgress.IsActive = retrying;
        FileHomeGoogleDriveAccess.Visibility = active?.Connection.Provider == "googledrive" ? Visibility.Visible : Visibility.Collapsed;
        bool loading = active is not null && active.RemoteCatalog is null && !active.State.HasSynced && !active.State.Summary.NeedsAttention &&
            ViewModel.GroupFolders.Count == 0 && ViewModel.GroupDocuments.Count == 0;
        FileHomeLoadingRing.IsActive = loading;
        FileHomeLoadingRing.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
        FileHomeEmptyIcon.Visibility = loading ? Visibility.Collapsed : Visibility.Visible;
        FileHomeEmptyText.Text = loading ? AppText.Get("LoadingCloudFolder_c0409d0") : failed
            ? AppText.Get("CouldnTSyncThisCloud_677bef3") : isTemporaryFileHome ? AppText.Get("NoTemporaryFilesOpen_8582e59") : AppText.Get("NoFilesInThisFolder_e09d9c6");
    }

    private bool UpdateCloudFolderIndicator(NavigationViewItem item, SidebarLinkedFolderItem folder)
    {
        if (CloudSessionForPath(folder.Path) is null) return false;
        item.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        if (item.Content is not Grid { Tag: "cloudStatus" } content)
        {
            content = new Grid { Tag = "cloudStatus", ColumnSpacing = 8, HorizontalAlignment = HorizontalAlignment.Stretch,
                ColumnDefinitions = { new() { Width = new GridLength(1, GridUnitType.Star) }, new() { Width = GridLength.Auto } } };
            content.Children.Add(new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            CloudSyncStatusView indicator = new() { VerticalAlignment = VerticalAlignment.Center }; Grid.SetColumn(indicator, 1); content.Children.Add(indicator);
            item.Content = content;
        }
        ((TextBlock)content.Children[0]).Text = folder.DisplayName;
        var state = CloudStatusForPath(folder.Path, isFolder: true);
        ((CloudSyncStatusView)content.Children[1]).Status = state;
        ToolTipService.SetToolTip(item, folder.Path + (state?.Message is { Length: > 0 } message ? "\n" + message : ""));
        return true;
    }

    private void BindDocumentCloudStatus(Grid surface, SidebarDocumentItem document)
    {
        var indicator = surface.Children.OfType<CloudSyncStatusView>().FirstOrDefault();
        if (indicator is null)
        {
            indicator = new() { VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(indicator, 2);
            surface.Children.Add(indicator);
        }
        document.CloudStatus = CloudStatusForPath(document.Path);
        indicator.SetBinding(CloudSyncStatusView.StatusProperty, new Binding { Source = document, Path = new PropertyPath(nameof(SidebarDocumentItem.CloudStatus)), Mode = BindingMode.OneWay });
    }

    private async Task RefreshCloudCacheIndexAsync(CloudSyncSession session, CloudSyncResult result)
    {
        string root = session.Synchronizer.CacheRoot;
        if (session.State.HasSynced && result.Downloaded + result.Removed == 0 && !result.FoldersChanged && linkedFolderEntries.ContainsKey(root)) return;
        var relocations = result.Relocations ?? [];
        IEnumerable<string> changedParents = relocations.SelectMany(move =>
            new[] { Path.GetDirectoryName(move.Source), Path.GetDirectoryName(move.Destination) }).OfType<string>();
        string[] expandedFolders = linkedFolderNavigationItems
            .Where(pair => pair.Value.IsExpanded && relocations.Any(move => move.IsFolder && move.DestinationFor(pair.Key) is not null))
            .Select(pair =>
            {
                string path = pair.Key;
                foreach (var move in relocations.Where(move => move.IsFolder))
                    path = move.DestinationFor(path) ?? path;
                return path;
            }).OrderBy(path => path.Length).ToArray();
        string[] paths = linkedFolderEntries.Keys.Where(path => IsPathInside(path, root))
            .Concat(changedParents).Concat(expandedFolders).Append(root).Append(activeGroupPath)
            .Where(path => IsPathInside(path, root))
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(path => path.Length).ToArray();
        foreach (string path in paths)
        {
            if (isDisposed || session.Cancellation.IsCancellationRequested) return;
            if (linkedFolderLoads.TryGetValue(path, out Task? pending)) await pending;
            if (Directory.Exists(path) && FindLinkedFolderRoot(path) is not null) await LoadLinkedFolderContentsAsync(path);
        }
        if (result.Relocations is { Count: > 0 } && !isDisposed)
        {
            foreach (string path in expandedFolders)
                if (FindLinkedFolderNavigationItem(path) is { } folder) folder.IsExpanded = true;
            if (!isTemporaryFileHome) SetActiveGroup(activeGroupPath);
            UpdateSidebarSelection();
            if (currentDocumentPath is { } active && IsPathInside(active, root))
                SelectActiveDocumentNavigationItem(reveal: true);
        }
    }

    private static bool HasInternetConnection()
    {
        try { return NetworkInformation.GetInternetConnectionProfile()?.GetNetworkConnectivityLevel() == NetworkConnectivityLevel.InternetAccess; }
        catch (System.Runtime.InteropServices.COMException) { return true; }
    }

    private void CloudNetworkStatusChanged(object sender)
    {
        if (!HasInternetConnection()) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (isDisposed) return;
            foreach (var session in cloudSyncSessions.Values.Where(session => session.State.Summary.Phase == CloudSyncPhase.Offline))
                session.NextAttempt = DateTimeOffset.MinValue;
        });
    }
}
