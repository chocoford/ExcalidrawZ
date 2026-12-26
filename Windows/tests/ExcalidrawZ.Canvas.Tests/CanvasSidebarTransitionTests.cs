using ExcalidrawZ.Canvas.Input;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Canvas.Tests;

[TestClass]
public sealed class CanvasSidebarTransitionTests
{
    private static readonly TimeSpan Duration = TimeSpan.FromMilliseconds(220);

    [TestMethod]
    [DataRow(0d, 350d)]
    [DataRow(350d, 0d)]
    public void AnimationStartsAtVisibleInsetAndFinishesAtTarget(double from, double to)
    {
        CanvasSidebarTransition transition = new(from, to, Duration);
        Assert.AreEqual(from, transition.GetInset(TimeSpan.Zero));
        Assert.AreEqual(to, transition.GetInset(Duration));
        Assert.AreEqual(to, transition.GetInset(Duration * 2));
        Assert.IsFalse(transition.IsComplete(Duration / 2));
        Assert.IsTrue(transition.IsComplete(Duration));
    }

    [TestMethod]
    [DataRow(0d, 350d)]
    [DataRow(350d, 0d)]
    public void ActualViewportInsetChangesMonotonicallyWithoutOvershoot(double from, double to)
    {
        CanvasSidebarTransition transition = new(from, to, Duration);
        double previous = from;
        for (int milliseconds = 1; milliseconds <= Duration.TotalMilliseconds; milliseconds++)
        {
            double current = transition.GetInset(TimeSpan.FromMilliseconds(milliseconds));
            Assert.IsTrue(current >= Math.Min(from, to) && current <= Math.Max(from, to));
            Assert.IsTrue(to > from ? current >= previous : current <= previous);
            previous = current;
        }
    }

    [TestMethod]
    public void ReversingMidAnimationContinuesFromCurrentViewportWithoutJumping()
    {
        CanvasSidebarTransition opening = new(0, 350, Duration);
        double visible = opening.GetInset(Duration / 3);
        CanvasSidebarTransition closing = new(visible, 0, Duration);
        Assert.AreEqual(visible, closing.GetInset(TimeSpan.Zero));
        double reversed = closing.GetInset(Duration / 4);
        CanvasSidebarTransition reopening = new(reversed, 350, Duration);
        Assert.AreEqual(reversed, reopening.GetInset(TimeSpan.Zero));
        Assert.AreEqual(350d, reopening.GetInset(Duration));
    }

    [TestMethod]
    public void DisabledAnimationsAndOutOfRangeTimesHaveExactEndpoints()
    {
        CanvasSidebarTransition immediate = new(0, 350, TimeSpan.Zero);
        Assert.AreEqual(350d, immediate.GetInset(TimeSpan.Zero));
        Assert.IsTrue(immediate.IsComplete(TimeSpan.Zero));
        CanvasSidebarTransition animated = new(0, 350, Duration);
        Assert.AreEqual(0d, animated.GetInset(TimeSpan.FromMilliseconds(-1)));
    }
}
