using ExcalidrawZ.Domain.Presentation;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Domain.Tests;

[TestClass]
public sealed class PresentationTests
{
    private static readonly string[] ReconciledOrder = ["b", "a", "c"];
    private static readonly string[] ForwardOrder = ["b", "c", "a"];
    private static readonly string[] BackwardOrder = ["c", "a", "b"];
    [TestMethod]
    public void ReconcileRetainsOrderSettingsAndNotesRemovesDeletedFramesAndAppendsNewFrames()
    {
        PresentationPage b = new("b", true, "zoom", 1.2, "Notes");
        PresentationConfiguration configuration = new() { Pages = [b, new("missing"), new("b"), new("a")] };
        var result = configuration.Reconcile(["a", "b", "c", "c"]);
        CollectionAssert.AreEqual(ReconciledOrder, result.Pages.Select(page => page.FrameId).ToArray());
        Assert.AreEqual(b, result.Pages[0]);
        Assert.AreEqual(4, configuration.Pages.Count);
    }

    [TestMethod]
    public void ReorderingMovesToTargetPositionInBothDirections()
    {
        PresentationConfiguration configuration = new() { Pages = [new("a"), new("b"), new("c")] };
        CollectionAssert.AreEqual(ForwardOrder, configuration.Move("a", "c").Pages.Select(page => page.FrameId).ToArray());
        CollectionAssert.AreEqual(BackwardOrder, configuration.Move("c", "a").Pages.Select(page => page.FrameId).ToArray());
        Assert.AreSame(configuration, configuration.Move("missing", "a"));
    }

    [TestMethod]
    public void NormalizationBoundsDurationAndFallsBackFromUnknownTransitions()
    {
        Assert.AreEqual(0.1, new PresentationPage("a", TransitionDuration: -2).Normalize().TransitionDuration);
        Assert.AreEqual(3, new PresentationPage("a", TransitionDuration: 10).Normalize().TransitionDuration);
        Assert.AreEqual(0.3, new PresentationPage("a", TransitionDuration: double.NaN).Normalize().TransitionDuration);
        Assert.AreEqual("none", new PresentationPage("a", Transition: "future").Normalize().Transition);
    }

    [TestMethod]
    public void PlaybackSkipsHiddenPagesAndUsesSelectedPageWhenVisible()
    {
        var playback = new PresentationPlayback([new("a"), new("hidden", true), new("c")], "c");
        Assert.AreEqual(1, playback.SelectedIndex);
        Assert.AreEqual(2, playback.Pages.Count);
        Assert.IsNull(playback.Move(1));
        Assert.AreEqual(0, new PresentationPlayback(playback.Pages, "hidden").SelectedIndex);
        Assert.ThrowsExactly<ArgumentException>(() => new PresentationPlayback([new("hidden", true)]));
    }

    [TestMethod]
    public void ReversePlaybackUsesTheCurrentPagesEnterTransition()
    {
        var playback = new PresentationPlayback([new("a", Transition: "zoom"), new("b", Transition: "slide", TransitionDuration: 1.2)]);
        var forward = playback.Move(1)!;
        var backward = playback.Move(-1)!;
        Assert.AreEqual("slide", forward.Transition);
        Assert.AreEqual("slide", backward.Transition);
        Assert.AreEqual(1.2, backward.Duration);
        Assert.IsTrue(forward.IsForward); Assert.IsFalse(backward.IsForward);
        Assert.IsNull(playback.Move(-1)); Assert.IsNull(playback.Move(0));
    }
}
