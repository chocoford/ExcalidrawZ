using System.Diagnostics;
using ExcalidrawZ.Canvas.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private readonly Stopwatch trailingSidebarAnimationClock = new();
    private CanvasSidebarTransition? trailingSidebarTransition;
    private bool isTrailingSidebarOpen;
    private double trailingSidebarWidth = 350;
    private double trailingSidebarInset;

    private void SetTrailingSidebarOpen(bool isOpen)
    {
        if (isTrailingSidebarOpen == isOpen) return;
        StopTrailingSidebarAnimation();
        isTrailingSidebarOpen = isOpen;
        TrailingSidebarPane.Visibility = Visibility.Visible;
        TrailingSidebarPane.IsHitTestVisible = isOpen;
        if (!isOpen && RootGrid.XamlRoot is { } root &&
            FocusManager.GetFocusedElement(root) is DependencyObject focused &&
            IsVisualDescendantOf(focused, TrailingSidebarPane))
        {
            CanvasWebView.Focus(FocusState.Programmatic);
        }

        double target = isOpen ? trailingSidebarWidth : 0;
        if (!CanvasPage.IsLoaded || currentPage != MainPage.Canvas || !AreSystemAnimationsEnabled() ||
            Math.Abs(target - trailingSidebarInset) < 0.5)
        {
            CompleteTrailingSidebarAnimation();
            return;
        }

        trailingSidebarTransition = new(trailingSidebarInset, target, TimeSpan.FromMilliseconds(220));
        trailingSidebarAnimationClock.Restart();
        CompositionTarget.Rendering += TrailingSidebarAnimation_Rendering;
    }

    private void TrailingSidebarAnimation_Rendering(object? sender, object args)
    {
        if (isDisposed) { StopTrailingSidebarAnimation(); return; }
        if (trailingSidebarTransition is not { } transition) return;
        TimeSpan elapsed = trailingSidebarAnimationClock.Elapsed;
        ApplyTrailingSidebarInset(transition.GetInset(elapsed));
        if (transition.IsComplete(elapsed)) CompleteTrailingSidebarAnimation();
    }

    private void ApplyTrailingSidebarInset(double inset)
    {
        trailingSidebarInset = inset;
        // Resize the actual WebView viewport; never translate or scale its parent.
        CanvasWorkspace.Margin = new Thickness(0, 0, inset, 0);
        CanvasToolbarHost.Margin = new Thickness(0, 0, inset, 0);
        TrailingSidebarPane.Width = trailingSidebarWidth;
        TrailingSidebarPaneTranslation.X = trailingSidebarWidth - inset;
        QueueCanvasToolbarLayout();
    }

    private void CompleteTrailingSidebarAnimation()
    {
        StopTrailingSidebarAnimation();
        ApplyTrailingSidebarInset(isTrailingSidebarOpen ? trailingSidebarWidth : 0);
        TrailingSidebarPane.Visibility = isTrailingSidebarOpen ? Visibility.Visible : Visibility.Collapsed;
    }

    private void StopTrailingSidebarAnimation()
    {
        CompositionTarget.Rendering -= TrailingSidebarAnimation_Rendering;
        trailingSidebarAnimationClock.Stop();
        trailingSidebarTransition = null;
    }

    private void CanvasPage_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        CanvasPage.Clip = new RectangleGeometry { Rect = new Rect(0, 0, args.NewSize.Width, args.NewSize.Height) };
    }
}
