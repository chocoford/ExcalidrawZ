using ExcalidrawZ.App.ViewModels;
using Microsoft.UI.Xaml;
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

    private FileOpenTransition? PrepareFileOpenTransition(
        string path,
        FrameworkElement? source,
        ImageSource? retainedCanvasPreview = null)
    {
        StopFileReturnTransition();
        CancelFileOpenTransition(activeFileOpenTransition, restoreCanvas: false);
        bool animationsEnabled = AreSystemAnimationsEnabled();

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

    private void ShowFileOpenCover(string path, ImageSource? retainedCanvasPreview = null)
    {
        SidebarDocumentItem? document = ViewModel.RecentDocuments.FirstOrDefault(
            item => string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase));
        bool previewMatchesTarget = string.Equals(currentDocumentPath, path, StringComparison.OrdinalIgnoreCase) &&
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

        // Sidebar and picker opens have no on-screen cover geometry to connect from.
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
        CanvasWebView.IsHitTestVisible = true;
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
            CanvasWebView.IsHitTestVisible = true;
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
            (currentDocumentPath is null && currentCollaborationRoom is null) || CanvasWebView.Opacity == 0)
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
