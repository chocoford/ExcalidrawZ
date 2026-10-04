using ExcalidrawZ.Canvas.Input;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Canvas.Tests;

[TestClass]
public sealed class CanvasKeyboardShortcutsTests
{
    [TestMethod]
    public void CustomOrderChangesNumbersButPreservesLetterShortcuts()
    {
        string[] order = ["text", "lasso", "rectangle"];
        Assert.IsTrue(CanvasKeyboardShortcuts.TryGetTool("1", order, out string? tool));
        Assert.AreEqual("text", tool);
        Assert.IsFalse(CanvasKeyboardShortcuts.TryGetTool("2", order, out _));
        Assert.IsFalse(CanvasKeyboardShortcuts.TryGetTool("0", order, out _));
        Assert.IsTrue(CanvasKeyboardShortcuts.TryGetTool("r", order, out tool));
        Assert.AreEqual("rectangle", tool);
    }

    [TestMethod]
    [DataRow("1", "selection")]
    [DataRow("2", "rectangle")]
    [DataRow("9", "image")]
    [DataRow("0", "eraser")]
    [DataRow("a", "arrow")]
    [DataRow("h", "hand")]
    public void TryGetToolMatchesMacToolbarShortcuts(string key, string expectedTool)
    {
        bool found = CanvasKeyboardShortcuts.TryGetTool(key, out string? tool);

        Assert.IsTrue(found);
        Assert.AreEqual(expectedTool, tool);
    }

    [TestMethod]
    [DataRow("q")]
    [DataRow("escape")]
    public void IsSupportedAcceptsNonToolCanvasActions(string key)
    {
        Assert.IsTrue(CanvasKeyboardShortcuts.IsSupported(key));
    }

    [TestMethod]
    [DataRow("A")]
    [DataRow("ctrl+a")]
    [DataRow("unknown")]
    public void IsSupportedRejectsModifiedOrUnknownKeys(string key)
    {
        Assert.IsFalse(CanvasKeyboardShortcuts.IsSupported(key));
    }

    [TestMethod]
    public void HeldSpaceIsNeverAOneShotNativeAction()
    {
        Assert.IsFalse(CanvasKeyboardShortcuts.IsSupported("space"));
        Assert.IsFalse(CanvasKeyboardShortcuts.IsForwardedAction("space"));
    }
}
