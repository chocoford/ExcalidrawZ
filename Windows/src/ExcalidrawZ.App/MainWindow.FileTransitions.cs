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
    private static readonly TimeSpan FileOpenCoverFadeDuration = TimeSpan.FromMilliseconds(140);

    private sealed record FileOpenTransition(
        int Generation,
        string FileId,
        long OpenGeneration,
        string? ConnectedAnimationKey,
        bool AnimationsEnabled,
        DateTimeOffset StartedAt);

    private int fileOpenTransitionGeneration;
    private long documentOpenRequestGeneration;
    private FileOpenTransition? activeFileOpenTransition;

    private FileOpenTransition? PrepareFileOpenTransition(
        string path,
        FrameworkElement? source,
        ImageSource? retainedCanvasPreview = null)
    {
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
            string.Equals(documentSyncSession.LoadedFileId, path, StringComparison.OrdinalIgnoreCase);
        FileOpenTransitionCover.Source = previewMatchesTarget ? retainedCanvasPreview ?? document?.CoverImage : document?.CoverImage;
        // Arm the opaque target cover immediately; an implicit fade-in would expose the old scene.
        FileOpenTransitionLayer.OpacityTransition = null;
        FileOpenTransitionLayer.Opacity = 1;
        FileOpenTransitionLayer.Visibility = Visibility.Visible;
        FileOpenTransitionSurface.Opacity = 1;
        // Keep WebView composition active under the cover so document.loaded acknowledges an actual paint.
        CanvasWebView.Opacity = 1;
        CanvasWebView.IsHitTestVisible = false;
        CanvasToolbar.Opacity = 0;
        CanvasToolbar.IsHitTestVisible = false;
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
                // Fall through to the cover cross-fade without blocking the open.
            }
        }

        // Sidebar and picker opens use a restrained Fluent cross-fade because
        // there is no on-screen cover geometry to connect from.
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

        if (!string.Equals(documentSyncSession.LoadedFileId, transition.FileId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The target drawing has not finished loading.");

        // The target cover stays opaque until this file has acknowledged its painted scene.
        CanvasWebView.Opacity = 1;
        CanvasWebView.IsHitTestVisible = true;
        CanvasToolbar.IsHitTestVisible = true;
        if (transition.AnimationsEnabled)
        {
            FileOpenTransitionLayer.OpacityTransition = new ScalarTransition { Duration = FileOpenCoverFadeDuration };
            FileOpenTransitionLayer.Opacity = 0;
            await Task.Delay(FileOpenCoverFadeDuration);
            if (!IsCurrentFileOpenTransition(transition) || transition.OpenGeneration != documentOpenRequestGeneration)
            {
                return;
            }
        }

        FileOpenTransitionLayer.Visibility = Visibility.Collapsed;
        FileOpenTransitionCover.Source = null;
        activeFileOpenTransition = null;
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
        FileOpenTransitionLayer.OpacityTransition = null;
        FileOpenTransitionLayer.Opacity = 0;
        FileOpenTransitionLayer.Visibility = Visibility.Collapsed;
        FileOpenTransitionCover.Source = null;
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
            currentDocumentPath is null || CanvasWebView.Opacity == 0)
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
