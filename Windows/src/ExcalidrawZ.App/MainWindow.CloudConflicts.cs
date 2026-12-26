using System.Text.Json;
using ExcalidrawZ.App.Views;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Storage.Cloud;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
namespace ExcalidrawZ.App;
public sealed partial class MainWindow
{
    private bool cloudConflictSheetOpen;
    private CancellationTokenSource? cloudConflictCancellation;
    private TaskCompletionSource? cloudConflictIdle;
    private enum CloudConflictReview { None, Unresolved, Resolved }

    private async Task<bool> ReviewCloudConflictAsync(CloudSyncSession session, Guid id, Func<bool> isCurrent)
    {
        if (isDisposed || cloudConflictSheetOpen || !isCurrent()) return false;
        if (!await FlushCurrentDocumentAsync() || !await FlushPresentationSettingsAsync() || isDisposed) return false;
        using CancellationTokenSource lifetime = CancellationTokenSource.CreateLinkedTokenSource(session.Cancellation.Token);
        var pending = (await session.Synchronizer.ListConflictsAsync(lifetime.Token)).FirstOrDefault(item => item.Id == id);
        if (pending is null || cloudConflictSheetOpen || isDisposed || !isCurrent()) return false;
        cloudConflictSheetOpen = true; cloudConflictCancellation = lifetime;
        TaskCompletionSource idle = new(TaskCreationOptions.RunContinuationsAsynchronously); cloudConflictIdle = idle;
        List<Task> work = []; bool resolved = false;
        try
        {
            CloudConflictResolutionView content = new(Path.GetFileNameWithoutExtension(pending.RelativePath)) { Width = Math.Max(280, Math.Min(800, RootGrid.XamlRoot.Size.Width - 112)), MaxHeight = Math.Max(260, RootGrid.XamlRoot.Size.Height - 128) };
            ContentDialog dialog = new() { XamlRoot = RootGrid.XamlRoot, RequestedTheme = RootGrid.ActualTheme, Content = content };
            dialog.Resources["ContentDialogMaxWidth"] = 880d;
            CloudConflictSnapshot? snapshot = null; int loadGeneration = 0;
            async Task<ImageSource?> Preview(byte[]? bytes)
            {
                if (bytes is null || LockedContentEnvelope.IsLocked(bytes)) return null;
                using JsonDocument document = JsonDocument.Parse(bytes);
                return await CreateCanvasDocumentPreviewAsync(document.RootElement, GetEffectiveTheme(), true, 640, lifetime.Token);
            }
            async Task Load()
            {
                content.SetLoading(); int generation = ++loadGeneration;
                try
                {
                    var next = await session.Synchronizer.PrepareConflictAsync(id, lifetime.Token);
                    var local = await Preview(next.Local); var remote = await Preview(next.Remote);
                    if (generation == loadGeneration && !lifetime.IsCancellationRequested) { snapshot = next; content.SetSnapshot(next, local, remote); }
                }
                catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
                catch (Exception failure) { if (generation == loadGeneration && !lifetime.IsCancellationRequested) content.ShowError(failure.Message); }
            }
            async Task Resolve(CloudConflictChoice choice)
            {
                if (snapshot is null) return; content.SetBusy(true);
                try { await session.Synchronizer.ResolveConflictAsync(snapshot, choice, lifetime.Token); resolved = true; dialog.Hide(); }
                catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
                catch (Exception failure) { if (!lifetime.IsCancellationRequested) content.ShowError(failure is CloudConflictException ? AppText.Get("OneOfTheVersionsChanged_4b6b346") : failure.Message); snapshot = null; }
                finally { if (!lifetime.IsCancellationRequested) content.SetBusy(false); }
            }
            content.Loaded += (_, _) => work.Add(Load());
            content.RefreshRequested += () => work.Add(Load());
            content.CloseRequested += () => dialog.Hide();
            content.ResolveRequested += choice => work.Add(Resolve(choice));
            using var registration = lifetime.Token.Register(() => DispatcherQueue.TryEnqueue(() => dialog.Hide()));
            await dialog.ShowAsync();
        }
        finally
        {
            try { await lifetime.CancelAsync(); await Task.WhenAll(work); }
            finally { cloudConflictSheetOpen = false; cloudConflictCancellation = null; idle.TrySetResult(); }
        }
        if (resolved && !isDisposed && !session.Cancellation.IsCancellationRequested)
        {
            session.PendingConflicts = await session.Synchronizer.ListConflictsAsync(session.Cancellation.Token);
            session.NextAttempt = DateTimeOffset.MinValue; ViewModel.StatusText = AppText.Get("CloudConflictResolved_802bb83");
            string path = Path.GetFullPath(Path.Combine(session.Synchronizer.CacheRoot, pending.RelativePath.Replace('/', Path.DirectorySeparatorChar)));
            if (!File.Exists(path))
            {
                // Choosing a deletion must also retire the editor's autosave identity.
                await documentTransitionGate.WaitAsync(session.Cancellation.Token);
                try
                {
                    ViewModel.RemoveRecentDocument(path);
                    if (string.Equals(currentDocumentPath, path, StringComparison.OrdinalIgnoreCase))
                    { ResetCurrentDocumentState(); ShowPage(MainPage.FileHome); }
                }
                finally { documentTransitionGate.Release(); }
                await RefreshLinkedDocumentFolderAsync(path);
                RefreshRecentDocumentNavigationItems();
            }
        }
        return resolved;
    }
    private async Task<CloudConflictReview> ReviewCloudConflictForPathAsync(string path, Func<bool> isCurrent)
    {
        var session = CloudSessionForPath(path);
        if (session is null) return CloudConflictReview.None;
        var pending = await session.Synchronizer.ListConflictsAsync(session.Cancellation.Token);
        var conflict = FindCloudConflict(session, path, pending);
        if (conflict is null) return CloudConflictReview.None;
        return await ReviewCloudConflictAsync(session, conflict.Id, isCurrent) ? CloudConflictReview.Resolved : CloudConflictReview.Unresolved;
    }

    private static CloudPendingConflict? FindCloudConflict(CloudSyncSession session, string path, IReadOnlyList<CloudPendingConflict> conflicts)
    {
        string relative = Path.GetRelativePath(session.Synchronizer.CacheRoot, path).Replace('\\', '/');
        return conflicts.FirstOrDefault(item => item.RelativePath.Equals(relative, StringComparison.OrdinalIgnoreCase));
    }
}
