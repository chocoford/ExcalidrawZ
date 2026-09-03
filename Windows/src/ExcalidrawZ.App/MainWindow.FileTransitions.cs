using ExcalidrawZ.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Animation;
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
        DateTimeOffset StartedAt);

    private int fileOpenTransitionGeneration;
    private FileOpenTransition? activeFileOpenTransition;

    private FileOpenTransition? PrepareFileOpenTransition(
        string path,
        FrameworkElement? source)
    {
        CancelFileOpenTransition(activeFileOpenTransition);
        if (!AreSystemAnimationsEnabled())
        {
            return null;
        }

        SidebarDocumentItem? document = ViewModel.RecentDocuments.FirstOrDefault(
            item => string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase));
        FileOpenTransitionCover.Source = document?.CoverImage;
        FileOpenTransitionSurface.Opacity = source is null ? 0 : 1;
        FileOpenTransitionSurface.Visibility = Visibility.Visible;
        CanvasWebView.Opacity = 0;
        CanvasToolbar.Opacity = 0;

        int generation = ++fileOpenTransitionGeneration;
        string? animationKey = null;
        if (source is not null)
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

        FileOpenTransition transition = new(generation, animationKey, DateTimeOffset.UtcNow);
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

        TimeSpan minimumPresentationDuration = transition!.ConnectedAnimationKey is not null
            ? FileOpenConnectedDuration
            : FileOpenFallbackHoldDuration;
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
        FileOpenTransitionSurface.Opacity = 0;
        await Task.Delay(FileOpenCoverFadeDuration);
        if (!IsCurrentFileOpenTransition(transition))
        {
            return;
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
        CanvasToolbar.Opacity = 1;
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
}
