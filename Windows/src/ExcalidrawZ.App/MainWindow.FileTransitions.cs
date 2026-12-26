using ExcalidrawZ.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;
using Windows.UI.ViewManagement;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private static readonly TimeSpan FileOpenConnectedDuration = TimeSpan.FromMilliseconds(280);
    private static readonly TimeSpan FileOpenFallbackHoldDuration = TimeSpan.FromMilliseconds(100);

    private sealed record FileOpenTransition(
        int Generation,
        string FileId,
        long OpenGeneration,
        string? ConnectedAnimationKey,
        bool AnimationsEnabled,
        DateTimeOffset StartedAt);

    private int fileOpenTransitionGeneration;
    private long documentOpenIntentGeneration;
    private long documentOpenRequestGeneration;
    private FileOpenTransition? activeFileOpenTransition;

    private async Task<FrameworkElement?> PrepareNewFileCardAsync(string path)
    {
        if (!AreSystemAnimationsEnabled() || ViewModel.GroupDocuments.FirstOrDefault(item =>
            string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase)) is not { } document) return null;

        _ = RevealFileCardCover(FileHomeDocumentsGrid, document);
        // Let the new card reach the compositor before capturing its connected animation source.
        TaskCompletionSource rendered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnRendering(object? sender, object args) => rendered.TrySetResult();
        CompositionTarget.Rendering += OnRendering;
        try { await rendered.Task.WaitAsync(TimeSpan.FromMilliseconds(150)); }
        catch (TimeoutException) { return null; }
        finally { CompositionTarget.Rendering -= OnRendering; }

        return !isDisposed && currentPage == MainPage.FileHome &&
            FindFileCardCover(FileHomeDocumentsGrid.ContainerFromItem(document)) is { IsLoaded: true } cover &&
            IsFileCardVisible(FileTransitionBounds(cover)) ? cover : null;
    }

    private FileOpenTransition? PrepareFileOpenTransition(
        string path,
        FrameworkElement? source,
        ImageSource? retainedCanvasPreview = null)
    {
        StopFileReturnTransition();
        CancelFileOpenTransition(activeFileOpenTransition, restoreCanvas: false);
        bool animationsEnabled = AreSystemAnimationsEnabled();
        if (animationsEnabled && source is not { IsLoaded: true }) source = FindFileOpenCardSource(path);

        ShowFileOpenCover(path, retainedCanvasPreview);

        int generation = ++fileOpenTransitionGeneration;
        string? animationKey = null;
        if (animationsEnabled && source is not null)
        {
            try
            {
                animationKey = $"file-open-{generation}";
                ConnectedAnimationService service = ConnectedAnimationService.GetForCurrentView();
                service.DefaultDuration = FileOpenConnectedDuration;
                service.PrepareToAnimate(animationKey, source);
            }
            catch
            {
                animationKey = null;
            }
        }

        FileOpenTransition transition = new(
            generation,
            path,
            documentOpenRequestGeneration,
            animationKey,
            animationsEnabled,
            DateTimeOffset.UtcNow);
        activeFileOpenTransition = transition;
        return transition;
    }

    private FrameworkElement? FindFileOpenCardSource(string path)
    {
        var (list, item, _) = FindFilePageCard(currentPage, path);
        if (list is not { IsLoaded: true, Visibility: Visibility.Visible } || item is null) return null;

        if (FindFileCardCover(list.ContainerFromItem(item)) is { IsLoaded: true } cover && IsFileCardVisible(cover, list))
            return cover;

        return RevealFileCardCover(list, item);
    }

    private (ListViewBase? List, object? Item, SidebarDocumentItem? Document) FindFilePageCard(
        MainPage page, string? path, CollaborationRoomItem? room = null)
    {
        if (page == MainPage.Collaboration) return (CollaborationRoomsList, room, room?.PreviewDocument);
        if (path is null || room is not null) return default;
        if (page == MainPage.Trash)
        {
            var deleted = TrashCardForPath(path);
            return (trashPage.DrawingGrid, deleted, deleted?.Document);
        }
        ListViewBase? list = page switch
        {
            MainPage.Home => HomeRecentDocumentsList,
            MainPage.FileHome => FileHomeDocumentsGrid,
            _ => null,
        };
        var document = list?.Items.OfType<SidebarDocumentItem>().FirstOrDefault(candidate =>
            string.Equals(candidate.Path, path, StringComparison.OrdinalIgnoreCase));
        return (list, document, document);
    }

    private void ShowFileOpenCover(string path, ImageSource? retainedCanvasPreview = null)
    {
        SidebarDocumentItem? document = TrashCardForPath(path)?.Document ?? ViewModel.RecentDocuments.FirstOrDefault(
            item => string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase));
        bool previewMatchesTarget = string.Equals(PresentedDrawingPath, path, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(documentSyncSession.LoadedPath, path, StringComparison.OrdinalIgnoreCase);
        SetFileOpenCoverDisplay(previewMatchesTarget ? retainedCanvasPreview ?? document?.CoverImage : document?.CoverImage,
            document?.CoverAccess == FileCoverAccess.Locked);
        // Keep the target preview opaque until the loaded canvas is ready.
        FileOpenTransitionLayer.Opacity = 1;
        FileOpenTransitionLayer.Visibility = Visibility.Visible;
        FileOpenTransitionSurface.Opacity = 1;
        // Keep WebView composition active under the cover so document.loaded acknowledges an actual paint.
        CanvasWebView.Opacity = 1;
        CanvasWebView.IsHitTestVisible = false;
        CanvasWebView.IsTabStop = false;
        CanvasToolbar.Opacity = 0;
        CanvasToolbar.IsHitTestVisible = false;
    }

    private void SetFileOpenCoverDisplay(ImageSource? image, bool locked)
    {
        FileOpenTransitionCover.Source = locked ? null : image;
        FileOpenLockIcon.Visibility = locked ? Visibility.Visible : Visibility.Collapsed;
        bool showLoading = !locked && image is null;
        FileOpenLoadingPanel.Visibility = showLoading ? Visibility.Visible : Visibility.Collapsed;
        FileOpenLoadingRing.IsActive = showLoading;
    }

    private void StartFileOpenTransition(FileOpenTransition? transition)
    {
        if (!IsCurrentFileOpenTransition(transition) || transition!.OpenGeneration != documentOpenRequestGeneration)
        {
            return;
        }

        CanvasPage.UpdateLayout();
        if (transition!.ConnectedAnimationKey is string animationKey)
        {
            try
            {
                ConnectedAnimation? animation = ConnectedAnimationService
                    .GetForCurrentView()
                    .GetAnimation(animationKey);
                if (animation is not null)
                {
                    animation.Configuration = new DirectConnectedAnimationConfiguration();
                    if (animation.TryStart(FileOpenTransitionSurface))
                    {
                        CanvasToolbar.Opacity = 1;
                        return;
                    }
                }
            }
            catch
            {
                // Keep the target cover visible without a connected animation.
            }
        }

        // Keep the preview visible if the current page has no matching card to animate from.
        FileOpenTransitionSurface.Opacity = 1;
        CanvasToolbar.Opacity = 1;
    }

    private async Task CompleteFileOpenTransitionAsync(FileOpenTransition? transition)
    {
        if (!IsCurrentFileOpenTransition(transition) || transition!.OpenGeneration != documentOpenRequestGeneration)
        {
            return;
        }

        TimeSpan minimumPresentationDuration = transition!.AnimationsEnabled &&
            transition.ConnectedAnimationKey is not null
            ? FileOpenConnectedDuration
            : transition.AnimationsEnabled ? FileOpenFallbackHoldDuration : TimeSpan.Zero;
        TimeSpan remaining = minimumPresentationDuration -
            (DateTimeOffset.UtcNow - transition.StartedAt);
        if (remaining > TimeSpan.Zero)
        {
            await Task.Delay(remaining);
        }

        if (!IsCurrentFileOpenTransition(transition) || transition.OpenGeneration != documentOpenRequestGeneration)
        {
            return;
        }

        if (!string.Equals(documentSyncSession.LoadedPath, transition.FileId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(AppText.Get("TheTargetDrawingHasNot_40c661a"));

        // The target has acknowledged its painted scene. Remove the preview in one step.
        CanvasWebView.Opacity = 1;
        FileOpenTransitionLayer.Visibility = Visibility.Collapsed;
        FileOpenTransitionCover.Source = null;
        FileOpenLoadingRing.IsActive = false;
        activeFileOpenTransition = null;
        CanvasWebView.IsHitTestVisible = CurrentDeletedDrawing is null;
        CanvasWebView.IsTabStop = CurrentDeletedDrawing is null;
        UpdateTrashDrawingInputGuard();
        CanvasToolbar.IsHitTestVisible = true;
        UpdateWindowMenuState();
    }

    private void CancelFileOpenTransition(FileOpenTransition? transition, bool restoreCanvas = true)
    {
        if (transition is not null && !ReferenceEquals(activeFileOpenTransition, transition)) return;
        if (transition?.ConnectedAnimationKey is string animationKey)
        {
            try
            {
                // Retrieving an animation consumes a prepared-but-not-started entry.
                // An already-running animation is covered by collapsing its target below.
                _ = ConnectedAnimationService.GetForCurrentView().GetAnimation(animationKey);
            }
            catch
            {
            }
        }

        fileOpenTransitionGeneration++;
        activeFileOpenTransition = null;
        FileOpenTransitionLayer.Opacity = 0;
        FileOpenTransitionLayer.Visibility = Visibility.Collapsed;
        FileOpenTransitionCover.Source = null;
        FileOpenLoadingRing.IsActive = false;
        if (restoreCanvas)
        {
            CanvasWebView.Opacity = 1;
            CanvasWebView.IsHitTestVisible = CurrentDeletedDrawing is null;
            CanvasWebView.IsTabStop = CurrentDeletedDrawing is null;
            CanvasToolbar.Opacity = 1;
            CanvasToolbar.IsHitTestVisible = ViewModel.IsCanvasReady;
        }
    }

    private bool IsCurrentFileOpenTransition(FileOpenTransition? transition)
    {
        return !isDisposed &&
            transition is not null &&
            ReferenceEquals(activeFileOpenTransition, transition) &&
            transition.Generation == fileOpenTransitionGeneration;
    }

    private static bool AreSystemAnimationsEnabled()
    {
        try
        {
            return new UISettings().AnimationsEnabled;
        }
        catch
        {
            return true;
        }
    }

    private async Task<ImageSource?> CaptureCurrentCanvasPreviewAsync()
    {
        if (canvasHost is null || currentPage != MainPage.Canvas ||
            (PresentedDrawingPath is null && currentCollaborationRoom is null) || CanvasWebView.Opacity == 0)
        {
            return null;
        }

        try
        {
            byte[]? bytes = await canvasHost.CapturePreviewAsync();
            if (bytes is null)
            {
                return null;
            }

            using InMemoryRandomAccessStream stream = new();
            using (DataWriter writer = new(stream.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(bytes);
                await writer.StoreAsync();
                writer.DetachStream();
            }
            stream.Seek(0);
            BitmapImage image = new();
            await image.SetSourceAsync(stream);
            return image;
        }
        catch
        {
            return null;
        }
    }
}
