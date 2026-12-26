using ExcalidrawZ.Domain.Presentation;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Domain.Tests;

[TestClass]
public sealed class PresentationPlaybackInputTests
{
    [TestMethod]
    [DataRow("N")]
    [DataRow("Enter")]
    [DataRow("PageDown")]
    [DataRow("Right")]
    [DataRow("Down")]
    [DataRow("Space")]
    public void PowerPointNextKeysAdvance(string key)
    {
        Assert.AreEqual(PresentationCommand.Next, new PresentationKeyboardInput().HandleKey(key, 4)!.Value.Command);
    }

    [TestMethod]
    [DataRow("P")]
    [DataRow("PageUp")]
    [DataRow("Left")]
    [DataRow("Up")]
    [DataRow("Back")]
    public void PowerPointPreviousKeysGoBack(string key)
    {
        Assert.AreEqual(PresentationCommand.Previous, new PresentationKeyboardInput().HandleKey(key, 4)!.Value.Command);
    }

    [TestMethod]
    [DataRow("Home", PresentationCommand.First)]
    [DataRow("End", PresentationCommand.Last)]
    [DataRow("B", PresentationCommand.ToggleBlackScreen)]
    [DataRow(".", PresentationCommand.ToggleBlackScreen)]
    [DataRow("W", PresentationCommand.ToggleWhiteScreen)]
    [DataRow(",", PresentationCommand.ToggleWhiteScreen)]
    [DataRow("Escape", PresentationCommand.Exit)]
    public void ScreenAndBoundaryKeysUsePowerPointCommands(string key, PresentationCommand expected)
    {
        Assert.AreEqual(expected, new PresentationKeyboardInput().HandleKey(key, 4)!.Value.Command);
    }

    [TestMethod]
    [DataRow("N", true, false)]
    [DataRow("P", true, false)]
    [DataRow("Right", false, true)]
    [DataRow("Space", true, false)]
    public void ModifiedKeysDoNotAccidentallyNavigate(string key, bool control, bool alt)
    {
        PresentationKeyboardInput input = new();
        input.HandleKey("2", 4);
        Assert.IsNull(input.HandleKey(key, 4, control, alt));
        Assert.AreEqual("", input.PendingSlideNumber);
    }

    [TestMethod]
    public void OverviewAndContextMenuCanBeOpenedFromTheKeyboard()
    {
        PresentationKeyboardInput input = new();
        Assert.AreEqual(PresentationCommand.ShowOverview, input.HandleKey("S", 4, control: true)!.Value.Command);
        Assert.AreEqual(PresentationCommand.ShowOverview, input.HandleKey("G", 4)!.Value.Command);
        Assert.AreEqual(PresentationCommand.ShowMenu, input.HandleKey("F10", 4, shift: true)!.Value.Command);
        Assert.AreEqual(PresentationCommand.ShowMenu, input.HandleKey("Application", 4)!.Value.Command);
        Assert.IsNull(input.HandleKey("F10", 4));
    }

    [TestMethod]
    public void NumberThenEnterJumpsToAVisiblePageAndBackspaceEditsTheNumber()
    {
        PresentationKeyboardInput input = new();
        Assert.AreEqual(PresentationCommand.None, input.HandleKey("1", 120)!.Value.Command);
        input.HandleKey("2", 120); input.HandleKey("9", 120); input.HandleKey("Back", 120);
        Assert.AreEqual("12", input.PendingSlideNumber);
        var jump = input.HandleKey("Enter", 120)!.Value;
        Assert.AreEqual(PresentationCommand.GoToSlide, jump.Command);
        Assert.AreEqual(11, jump.SlideIndex);
        Assert.AreEqual("", input.PendingSlideNumber);
    }

    [TestMethod]
    public void InvalidNumbersAreConsumedWithoutAdvancingAndCannotOverflow()
    {
        PresentationKeyboardInput input = new();
        input.HandleKey("0", 2);
        Assert.AreEqual(PresentationCommand.None, input.HandleKey("Enter", 2)!.Value.Command);
        for (int index = 0; index < 100; index++) input.HandleKey("9", 2);
        Assert.AreEqual(6, input.PendingSlideNumber.Length);
        Assert.AreEqual(PresentationCommand.None, input.HandleKey("Enter", 2)!.Value.Command);
        input.HandleKey("1", 2); input.Clear();
        Assert.AreEqual(PresentationCommand.Next, input.HandleKey("Enter", 2)!.Value.Command);
    }

    [TestMethod]
    [DataRow("B")]
    [DataRow("W")]
    [DataRow("G")]
    [DataRow(".")]
    [DataRow(",")]
    [DataRow("Escape")]
    public void HeldToggleKeysDoNotFlickerWhileNavigationKeysCanRepeat(string key)
    {
        PresentationKeyboardInput input = new();
        Assert.AreEqual(PresentationCommand.None, input.HandleKey(key, 4, repeated: true)!.Value.Command);
        Assert.AreEqual(PresentationCommand.Next, input.HandleKey("Right", 4, repeated: true)!.Value.Command);
    }

    [TestMethod]
    public void WheelAccumulatesSmallDeltasAndSuppressesTheSameInertialScrollBurst()
    {
        PresentationWheelInput input = new();
        for (int index = 0; index < 11; index++) Assert.AreEqual(0, input.Push(-10, TimeSpan.FromMilliseconds(index * 10)));
        Assert.AreEqual(1, input.Push(-10, TimeSpan.FromMilliseconds(110)));
        for (int index = 120; index < 1000; index += 20) Assert.AreEqual(0, input.Push(-120, TimeSpan.FromMilliseconds(index)));
        Assert.AreEqual(1, input.Push(-120, TimeSpan.FromMilliseconds(1300)));
    }

    [TestMethod]
    public void WheelReversesImmediatelyAndLargeDeltasOnlyAdvanceOnePage()
    {
        PresentationWheelInput input = new();
        Assert.AreEqual(1, input.Push(int.MinValue, TimeSpan.Zero));
        Assert.AreEqual(-1, input.Push(360, TimeSpan.FromMilliseconds(10)));
        Assert.AreEqual(0, input.Push(120, TimeSpan.FromMilliseconds(20)));
        input.Clear();
        Assert.AreEqual(-1, input.Push(120, TimeSpan.FromMilliseconds(30)));
    }

    [TestMethod]
    public void EndScreenCanGoBackAndOnlyAnotherAdvanceExits()
    {
        PresentationPlayback playback = new([new("a"), new("b")]);
        Assert.IsNotNull(playback.Execute(new(PresentationCommand.Next)).Navigation);
        Assert.IsFalse(playback.Execute(new(PresentationCommand.Next)).ShouldExit);
        Assert.IsTrue(playback.IsAtEnd);
        Assert.AreEqual(1, playback.SelectedIndex);
        Assert.IsNull(playback.Execute(new(PresentationCommand.Previous)).Navigation);
        Assert.IsFalse(playback.IsAtEnd);
        playback.Execute(new(PresentationCommand.Next));
        Assert.IsTrue(playback.Execute(new(PresentationCommand.Next)).ShouldExit);
    }

    [TestMethod]
    public void BlackAndWhiteScreensToggleWithoutChangingSlidesAndClickResumesBeforeAdvancing()
    {
        PresentationPlayback playback = new([new("a"), new("b")]);
        playback.Execute(new(PresentationCommand.ToggleBlackScreen));
        Assert.AreEqual(PresentationBlankScreen.Black, playback.BlankScreen);
        playback.Execute(new(PresentationCommand.ToggleWhiteScreen));
        Assert.AreEqual(PresentationBlankScreen.White, playback.BlankScreen);
        playback.Execute(new(PresentationCommand.Next));
        Assert.AreEqual(PresentationBlankScreen.None, playback.BlankScreen);
        Assert.AreEqual(0, playback.SelectedIndex);
        playback.Execute(new(PresentationCommand.ToggleBlackScreen));
        playback.Execute(new(PresentationCommand.ToggleBlackScreen));
        Assert.AreEqual(PresentationBlankScreen.None, playback.BlankScreen);
        playback.Execute(new(PresentationCommand.ToggleWhiteScreen));
        Assert.IsTrue(playback.Execute(new(PresentationCommand.Exit)).ShouldExit);
    }

    [TestMethod]
    public void JumpsAreImmediateSkipHiddenPagesAndLeaveBlankAndEndModes()
    {
        PresentationPlayback playback = new([new("a"), new("hidden", true), new("b", Transition: "zoom"), new("c")]);
        playback.Execute(new(PresentationCommand.ToggleBlackScreen));
        var jump = playback.Execute(new(PresentationCommand.GoToSlide, 1)).Navigation!;
        Assert.AreEqual("b", playback.Pages[playback.SelectedIndex].FrameId);
        Assert.AreEqual("none", jump.Transition);
        Assert.AreEqual(PresentationBlankScreen.None, playback.BlankScreen);
        playback.Execute(new(PresentationCommand.Last));
        playback.Execute(new(PresentationCommand.Next));
        Assert.IsTrue(playback.IsAtEnd);
        playback.Execute(new(PresentationCommand.GoToSlide, 999));
        Assert.IsTrue(playback.IsAtEnd);
        playback.Execute(new(PresentationCommand.First));
        Assert.IsFalse(playback.IsAtEnd);
        Assert.AreEqual(0, playback.SelectedIndex);
    }
}
