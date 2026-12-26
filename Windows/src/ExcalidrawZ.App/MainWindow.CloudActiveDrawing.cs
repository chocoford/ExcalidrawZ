using ExcalidrawZ.Canvas.Bridge;
using ExcalidrawZ.Canvas.Hosting;
using ExcalidrawZ.Storage.Cloud;
using ExcalidrawZ.Storage.Documents;
using Microsoft.UI.Xaml.Media;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private bool isApplyingCloudRefresh;

    private async Task CheckActiveCloudDrawingAsync(CloudSyncSession session, string path)
    {
        session.NextDrawingCheck = DateTimeOffset.UtcNow.AddSeconds(10);
        session.LastCheckedDrawing = path;
        var token = session.Cancellation.Token;
        long intent = documentOpenIntentGeneration, request = documentOpenRequestGeneration, navigation = linkedFolderNavigationGeneration;
        bool IsCurrent() => !isDisposed && !token.IsCancellationRequested && currentPage == MainPage.Canvas &&
            currentCollaborationRoom is null && securityLockedDocumentPath is null && path == currentDocumentPath &&
            intent == documentOpenIntentGeneration && request == documentOpenRequestGeneration && navigation == linkedFolderNavigationGeneration &&
            pendingDocumentLoad is null && activeFileOpenTransition is null;
        if (!IsCurrent() || ViewModel.IsDirty || !File.Exists(path)) return;

        string relative = CloudRelativePath(session, path);
        bool beganTransfer = false;
        var phase = CloudSyncPhase.Synced;
        string? message = null;
        WebViewCanvasHost? pausedHost = null;
        string? pauseId = null;
        bool ownsTransition = false;

        Task<bool> PrepareReplacementAsync()
        {
            // The storage callback runs only after downloading, with the cache write gate held.
            // Try the transition gate without waiting, since navigation can already be saving.
            TaskCompletionSource<bool> prepared = new(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!DispatcherQueue.TryEnqueue(async () =>
            {
                try
                {
                    if (!IsCurrent() || ViewModel.IsDirty || isSavingDrawingDeparture || isClosingAfterFlush ||
                        cloudConflictSheetOpen || isInsertDialogOpen || exportDialog is not null ||
                        VisualTreeHelper.GetOpenPopupsForXamlRoot(RootGrid.XamlRoot).Count > 0 ||
                        canvasHost is not { } host || documentSyncSession.LoadedFileId is not { } fileId ||
                        !documentTransitionGate.Wait(0, token))
                    {
                        prepared.TrySetResult(false);
                        return;
                    }
                    ownsTransition = isApplyingCloudRefresh = true;
                    pausedHost = host;
                    pauseId = Guid.NewGuid().ToString("N");
                    var reply = await host.Client.RequestAsync(BridgeMessage.Create(BridgeEvents.PauseForCloudRefresh,
                        new { fileId, pauseId }), BridgeEvents.CloudRefreshPaused, TimeSpan.FromSeconds(1), token);
                    prepared.TrySetResult(reply.GetProperty("paused").GetBoolean() && IsCurrent() && !ViewModel.IsDirty);
                }
                catch (Exception error) { prepared.TrySetException(error); }
            })) prepared.TrySetResult(false);
            return prepared.Task;
        }

        try
        {
            var change = await session.Synchronizer.CheckActiveDrawingAsync(path, new CloudProgress(update =>
            {
                beganTransfer |= update.Phase == CloudSyncPhase.Downloading;
                if (session.State.Report(update)) QueueCloudStatusRefresh();
            }), () => !cloudEditorIsDirty && openingCloudEditorPath is null &&
                string.Equals(cloudEditorPath, path, StringComparison.OrdinalIgnoreCase), PrepareReplacementAsync, token);
            if (change == ActiveCloudDrawingChange.Downloaded) session.PendingDrawingReload = path;
            if (change == ActiveCloudDrawingChange.RefreshFolder) session.NextWorkspaceSync = DateTimeOffset.MinValue;
            if (change == ActiveCloudDrawingChange.Conflict)
            {
                phase = CloudSyncPhase.Conflict;
                session.PendingConflicts = await session.Synchronizer.ListConflictsAsync(token);
                if (IsCurrent() && !cloudConflictSheetOpen && !isInsertDialogOpen && exportDialog is null &&
                    VisualTreeHelper.GetOpenPopupsForXamlRoot(RootGrid.XamlRoot).Count == 0 &&
                    FindCloudConflict(session, path, session.PendingConflicts) is { } conflict && session.NotifiedConflicts.Add(conflict.Id))
                {
                    if (!await ReviewCloudConflictAsync(session, conflict.Id, IsCurrent)) return;
                    phase = CloudSyncPhase.Synced;
                    session.PendingDrawingReload = path;
                }
                else return;
            }
            if (session.PendingDrawingReload == path && IsCurrent() && !ViewModel.IsDirty && !cloudConflictSheetOpen &&
                exportDialog is null && !isInsertDialogOpen && File.Exists(path))
            {
                if (!ownsTransition && !await PrepareReplacementAsync()) return;
                var cached = await DocumentFileAccess.ReadAsync(path, token);
                if (!IsCurrent() || ViewModel.IsDirty) return;
                if (cached.Version != currentDocumentDiskVersion)
                    await OpenDocumentAsync(path, forceReload: true, backgroundCloudRefresh: true, ownsCloudRefreshTransition: ownsTransition);
                if (IsCurrent() && cached.Version == currentDocumentDiskVersion) session.PendingDrawingReload = null;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            phase = CloudSyncPhase.Failed;
            message = error.Message;
            if (error is CloudRateLimitedException { RetryAt: { } retryAt } && retryAt > session.NextDrawingCheck)
                session.NextDrawingCheck = retryAt;
            System.Diagnostics.Debug.WriteLine($"Cloud drawing check: {message}");
        }
        finally
        {
            if (ownsTransition)
            {
                try { pausedHost?.Send(BridgeMessage.Create(BridgeEvents.ResumeAfterCloudRefresh, new { pauseId })); }
                catch (Exception error) { System.Diagnostics.Debug.WriteLine($"Resume cloud editor: {error.Message}"); }
                finally
                {
                    isApplyingCloudRefresh = false;
                    documentTransitionGate.Release();
                }
            }
            if (beganTransfer) session.State.FinishDrawingCheck(relative, phase, message);
            QueueCloudStatusRefresh();
        }
    }
}
