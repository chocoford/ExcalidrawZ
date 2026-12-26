using ExcalidrawZ.Storage.Cloud;
using ExcalidrawZ.Storage.Documents;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private async Task PublishCloudCatalogAsync(CloudSyncSession session,
        IReadOnlyDictionary<string, IReadOnlyList<DrawingBrowserEntry>> catalog)
    {
        if (isDisposed || session.Cancellation.IsCancellationRequested ||
            cloudSyncSessions.GetValueOrDefault(session.Connection.Id) != session) return;
        var previous = session.RemoteCatalog;
        session.RemoteCatalog = catalog;
        if (currentPage == MainPage.Home) UpdateCloudBrowsePriority();
        session.SuppressedCatalogEntries.RemoveWhere(path => !(catalog.GetValueOrDefault(Path.GetDirectoryName(path)!) ?? [])
            .Any(entry => entry.Path.Equals(path, StringComparison.OrdinalIgnoreCase)));
        string root = session.Synchronizer.CacheRoot;
        var folders = linkedFolderEntries.Keys.Where(path => IsPathInside(path, root)).Append(root)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (string folder in folders)
        {
            if (isDisposed || session.Cancellation.IsCancellationRequested) return;
            if (!Directory.Exists(folder) || (previous is not null &&
                (previous.GetValueOrDefault(folder) ?? []).SequenceEqual(catalog.GetValueOrDefault(folder) ?? []))) continue;
            try
            {
                if (linkedFolderLoads.TryGetValue(folder, out var pending)) await pending;
                if (!isDisposed && !session.Cancellation.IsCancellationRequested) await LoadLinkedFolderContentsAsync(folder);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or OperationCanceledException)
            { System.Diagnostics.Debug.WriteLine($"Cloud folder metadata refresh: {error.Message}"); }
        }
    }

    private IReadOnlyList<DrawingBrowserEntry> CombineCloudCatalog(string folder, IReadOnlyList<DrawingBrowserEntry> cached)
    {
        if (!IsPathInside(folder, CloudDataPath)) return cached;
        var session = CloudSessionForPath(folder);
        var remote = session?.RemoteCatalog;
        var indexed = remote is null ? linkedFolderEntries.GetValueOrDefault(folder)?.Where(entry => entry.IsCloudPlaceholder)
            : remote.GetValueOrDefault(folder);
        if (indexed is null) return cached;
        return cached.Concat(indexed.Where(entry => session?.SuppressedCatalogEntries.Contains(entry.Path) != true))
            .DistinctBy(entry => entry.Path, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static void CompleteCloudDrawingRequest(CloudSyncSession session, string path)
    {
        if (string.Equals(session.RequestedDrawing, CloudRelativePath(session, path), StringComparison.OrdinalIgnoreCase))
            session.DrawingReady?.TrySetResult();
    }

    private async Task WaitForCloudDrawingAsync(string path, Func<bool> isCurrent)
    {
        if (File.Exists(path) || CloudSessionForPath(path) is not { } session) return;
        if (!ViewModel.RecentDocuments.Any(document => document.IsCloudPlaceholder && string.Equals(document.Path, path, StringComparison.OrdinalIgnoreCase))) return;
        session.DrawingReady?.TrySetResult();
        TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        session.DrawingReady = ready;
        session.RequestedDrawing = null;
        try
        {
            if (!session.NeedsAuthorization)
            {
                if (!session.RequestedDownloads.TryGetValue(path, out var requested))
                {
                    requested = session.Synchronizer.DownloadRequestedDrawingAsync(path,
                        new CloudProgress(progress => { if (session.State.Report(progress)) QueueCloudStatusRefresh(); }),
                        session.Cancellation.Token);
                    session.RequestedDownloads.Add(path, requested);
                }
                try
                {
                    if (await requested)
                    {
                        session.State.FinishDrawingCheck(CloudRelativePath(session, path), CloudSyncPhase.Synced);
                        QueueCloudCacheAddition(path);
                        QueueCloudStatusRefresh();
                        return;
                    }
                    session.State.FinishDrawingCheck(CloudRelativePath(session, path), CloudSyncPhase.Queued);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    session.State.FinishDrawingCheck(CloudRelativePath(session, path), CloudSyncPhase.Failed, error.Message);
                    QueueCloudStatusRefresh();
                    throw;
                }
                finally
                {
                    if (session.RequestedDownloads.GetValueOrDefault(path) == requested) session.RequestedDownloads.Remove(path);
                }
            }
            if (!isCurrent() || session.DrawingReady != ready) return;
            session.RequestedDrawing = CloudRelativePath(session, path);
            session.Synchronizer.NotifyDrawingPriorityChanged();
            if (session.Running.IsCompleted && !session.NeedsAuthorization) session.Running = SyncCloudSessionAsync(session);
            if (!session.NeedsAuthorization && !File.Exists(path)) await ready.Task.WaitAsync(session.Cancellation.Token);
            if (isCurrent() && !File.Exists(path))
                throw new IOException(session.State.Warning?.Message ?? AppText.Get("CouldnTSyncThisCloud_677bef3"));
        }
        catch (OperationCanceledException) when (session.Cancellation.IsCancellationRequested) { }
        finally
        {
            if (session.DrawingReady == ready)
            {
                session.RequestedDrawing = null;
                session.DrawingReady = null;
                session.Synchronizer.NotifyDrawingPriorityChanged();
            }
        }
    }

    private void UpdateCloudBrowsePriority()
    {
        var recent = currentPage == MainPage.Home
            ? cloudSyncSessions.Values.SelectMany(session =>
                (session.RemoteCatalog?.Values.SelectMany(entries => entries) ?? [])
                .Select(entry => (Session: session, Entry: entry)))
                .OrderByDescending(item => item.Entry.ModifiedAt).Take(20).ToLookup(item => item.Session, item => item.Entry.Path)
            : null;
        foreach (var session in cloudSyncSessions.Values)
        {
            var recentPaths = recent?[session].Select(path => CloudRelativePath(session, path)).ToArray() ?? [];
            string? folder = currentPage == MainPage.FileHome && IsPathInside(activeGroupPath, session.Synchronizer.CacheRoot)
                ? CloudRelativePath(session, activeGroupPath)
                : null;
            if (folder == ".") folder = "";
            if (session.PreferredFolder == folder && session.RecentDrawings.SequenceEqual(recentPaths, StringComparer.OrdinalIgnoreCase)) continue;
            session.RecentDrawings = recentPaths;
            session.PreferredFolder = folder;
            session.Synchronizer.NotifyDrawingPriorityChanged();
        }
    }

    private static string CloudRelativePath(CloudSyncSession session, string path) =>
        Path.GetRelativePath(session.Synchronizer.CacheRoot, path).Replace('\\', '/');

    private static void SuppressCloudCatalogEntry(CloudSyncSession session, string path) => session.SuppressedCatalogEntries.Add(path);
}
