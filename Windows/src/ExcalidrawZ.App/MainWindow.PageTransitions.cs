using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private enum PageTransitionDirection
    {
        Automatic,
        None,
        Forward,
        Backward,
        CrossFade,
    }

    private int pageTransitionGeneration;

    private void PreparePageVisibility(MainPage previousPage, MainPage targetPage)
    {
        foreach ((MainPage page, FrameworkElement element) in PageElements())
        {
            if (page != MainPage.Canvas)
            {
                element.Visibility = page == previousPage || page == targetPage
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }

            element.IsHitTestVisible = page == targetPage;
        }

        // WebView2 owns a composition surface of its own. Hide that surface as
        // soon as navigation leaves Canvas instead of trying to animate its
        // parent visual like an ordinary XAML page.
        CanvasPage.Opacity = targetPage == MainPage.Canvas ? 1 : 0;
        CanvasToolbar.Visibility = targetPage == MainPage.Canvas
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void CompletePageVisibility(MainPage targetPage)
    {
        foreach ((MainPage page, FrameworkElement element) in PageElements())
        {
            if (page != MainPage.Canvas)
            {
                Microsoft.UI.Composition.Visual visual =
                    ElementCompositionPreview.GetElementVisual(element);
                visual.StopAnimation("Opacity");
                visual.StopAnimation("Offset");
                visual.Opacity = 1;
                visual.Offset = Vector3.Zero;
            }

            if (page != MainPage.Canvas)
            {
                element.Visibility = page == targetPage
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }
            element.IsHitTestVisible = page == targetPage;
        }

        CanvasPage.Opacity = targetPage == MainPage.Canvas ? 1 : 0;
        CanvasToolbar.Visibility = targetPage == MainPage.Canvas
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void BeginPageTransition(
        MainPage previousPage,
        MainPage targetPage,
        PageTransitionDirection requestedDirection)
    {
        int generation = ++pageTransitionGeneration;
        PageTransitionDirection direction = ResolvePageTransitionDirection(
            previousPage,
            targetPage,
            requestedDirection);

        if (!AreSystemAnimationsEnabled())
        {
            CompletePageVisibility(targetPage);
            return;
        }

        FrameworkElement outgoingElement = PageElement(previousPage);
        FrameworkElement incomingElement = PageElement(targetPage);
        Microsoft.UI.Composition.Visual? outgoing = previousPage == MainPage.Canvas
            ? null
            : ElementCompositionPreview.GetElementVisual(outgoingElement);
        Microsoft.UI.Composition.Visual? incoming = targetPage == MainPage.Canvas
            ? null
            : ElementCompositionPreview.GetElementVisual(incomingElement);
        Compositor compositor = (incoming ?? outgoing)!.Compositor;

        foreach ((MainPage page, FrameworkElement element) in PageElements())
        {
            if (page == MainPage.Canvas)
            {
                continue;
            }
            Microsoft.UI.Composition.Visual visual = ElementCompositionPreview.GetElementVisual(element);
            visual.StopAnimation("Opacity");
            visual.StopAnimation("Offset");
            visual.Opacity = 1;
            visual.Offset = Vector3.Zero;
        }

        float incomingOffset = direction switch
        {
            PageTransitionDirection.Forward => 36,
            PageTransitionDirection.Backward => -36,
            _ => 0,
        };
        float outgoingOffset = direction switch
        {
            PageTransitionDirection.Forward => -12,
            PageTransitionDirection.Backward => 12,
            _ => 0,
        };
        TimeSpan duration = direction == PageTransitionDirection.CrossFade
            ? TimeSpan.FromMilliseconds(140)
            : TimeSpan.FromMilliseconds(220);
        CubicBezierEasingFunction easing = compositor.CreateCubicBezierEasingFunction(
            new Vector2(0.1f, 0.9f),
            new Vector2(0.2f, 1f));

        if (incoming is not null)
        {
            incoming.Offset = new Vector3(incomingOffset, 0, 0);
            incoming.Opacity = 0;
        }
        if (outgoing is not null)
        {
            outgoing.Offset = Vector3.Zero;
            outgoing.Opacity = 1;
        }

        Vector3KeyFrameAnimation incomingOffsetAnimation = compositor.CreateVector3KeyFrameAnimation();
        incomingOffsetAnimation.Duration = duration;
        incomingOffsetAnimation.InsertKeyFrame(1, Vector3.Zero, easing);
        ScalarKeyFrameAnimation incomingOpacityAnimation = compositor.CreateScalarKeyFrameAnimation();
        incomingOpacityAnimation.Duration = duration;
        incomingOpacityAnimation.InsertKeyFrame(1, 1, easing);

        Vector3KeyFrameAnimation outgoingOffsetAnimation = compositor.CreateVector3KeyFrameAnimation();
        outgoingOffsetAnimation.Duration = duration;
        outgoingOffsetAnimation.InsertKeyFrame(1, new Vector3(outgoingOffset, 0, 0), easing);
        ScalarKeyFrameAnimation outgoingOpacityAnimation = compositor.CreateScalarKeyFrameAnimation();
        outgoingOpacityAnimation.Duration = duration;
        outgoingOpacityAnimation.InsertKeyFrame(1, 0, easing);

        CompositionScopedBatch batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        batch.Completed += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (generation == pageTransitionGeneration)
            {
                CompletePageVisibility(targetPage);
            }
        });
        incoming?.StartAnimation("Offset", incomingOffsetAnimation);
        incoming?.StartAnimation("Opacity", incomingOpacityAnimation);
        outgoing?.StartAnimation("Offset", outgoingOffsetAnimation);
        outgoing?.StartAnimation("Opacity", outgoingOpacityAnimation);
        batch.End();
    }

    private static PageTransitionDirection ResolvePageTransitionDirection(
        MainPage previousPage,
        MainPage targetPage,
        PageTransitionDirection requestedDirection)
    {
        if (requestedDirection != PageTransitionDirection.Automatic)
        {
            return requestedDirection;
        }
        if (targetPage == MainPage.Settings)
        {
            return PageTransitionDirection.Forward;
        }
        if (previousPage == MainPage.Settings)
        {
            return PageTransitionDirection.Backward;
        }

        int previousDepth = PageDepth(previousPage);
        int targetDepth = PageDepth(targetPage);
        return targetDepth == previousDepth
            ? PageTransitionDirection.CrossFade
            : targetDepth > previousDepth
                ? PageTransitionDirection.Forward
                : PageTransitionDirection.Backward;
    }

    private static int PageDepth(MainPage page) => page switch
    {
        MainPage.Home or MainPage.Collaboration => 0,
        MainPage.FileHome or MainPage.Trash => 1,
        MainPage.Canvas => 2,
        MainPage.Settings => 3,
        _ => 0,
    };

    private FrameworkElement PageElement(MainPage page) => page switch
    {
        MainPage.Home => HomePage,
        MainPage.FileHome => FileHomePage,
        MainPage.Trash => trashPage,
        MainPage.Collaboration => CollaborationPage,
        MainPage.Settings => SettingsViewControl,
        MainPage.Canvas => CanvasPage,
        _ => HomePage,
    };

    private IEnumerable<(MainPage Page, FrameworkElement Element)> PageElements()
    {
        yield return (MainPage.Home, HomePage);
        yield return (MainPage.FileHome, FileHomePage);
        yield return (MainPage.Trash, trashPage);
        yield return (MainPage.Collaboration, CollaborationPage);
        yield return (MainPage.Settings, SettingsViewControl);
        yield return (MainPage.Canvas, CanvasPage);
    }
}
