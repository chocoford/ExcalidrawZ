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
        string? ConnectedAnimationKey,
        bool AnimationsEnabled,
        DateTimeOffset StartedAt);

    private int fileOpenTransitionGeneration;
    private FileOpenTransition? activeFileOpenTransition;

    private FileOpenTransition? PrepareFileOpenTransition(
        string path,
        FrameworkElement? source,
        ImageSource? retainedCanvasPreview = null)
    {
        CancelFileOpenTransition(activeFileOpenTransition);
        bool animationsEnabled = AreSystemAnimationsEnabled();

        SidebarDocumentItem? document = ViewModel.RecentDocuments.FirstOrDefault(
            item => string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase));
        FileOpenTransitionCover.Source = retainedCanvasPreview ?? document?.CoverImage;
        FileOpenTransitionSurface.Opacity = 1;
        FileOpenTransitionSurface.Visibility = Visibility.Visible;
        CanvasWebView.Opacity = 0;
        CanvasWebView.IsHitTestVisible = false;
        CanvasToolbar.Opacity = 0;
        CanvasToolbar.IsHitTestVisible = false;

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
                FileOpenTransitionSurface.Opacity = 0;
            }
        }

        FileOpenTransition transition = new(
            generation,
            animationKey,
            animationsEnabled,
            DateTimeOffset.UtcNow);
        activeFileOpenTransition = transition;
        return transition;
    }

    private void StartFileOpenTransition(FileOpenTransition? transition)
    {
        if (!IsCurrentFileOpenTransition(transition))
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
        if (!IsCurrentFileOpenTransition(transition))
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

        if (!IsCurrentFileOpenTransition(transition))
        {
            return;
        }

        // The live WebView stays fully hidden until the connected motion has
        // reached the viewport. The cover then hands off to the loaded canvas.
        CanvasWebView.Opacity = 1;
        CanvasWebView.IsHitTestVisible = true;
        CanvasToolbar.IsHitTestVisible = true;
        if (transition.AnimationsEnabled)
        {
            FileOpenTransitionSurface.Opacity = 0;
            await Task.Delay(FileOpenCoverFadeDuration);
            if (!IsCurrentFileOpenTransition(transition))
            {
                return;
            }
        }

        FileOpenTransitionSurface.Visibility = Visibility.Collapsed;
        FileOpenTransitionCover.Source = null;
        activeFileOpenTransition = null;
    }

    private void CancelFileOpenTransition(FileOpenTransition? transition)
    {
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
        FileOpenTransitionSurface.Opacity = 0;
        FileOpenTransitionSurface.Visibility = Visibility.Collapsed;
        FileOpenTransitionCover.Source = null;
        CanvasWebView.Opacity = 1;
        CanvasWebView.IsHitTestVisible = true;
        CanvasToolbar.Opacity = 1;
        CanvasToolbar.IsHitTestVisible = ViewModel.IsCanvasReady;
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
