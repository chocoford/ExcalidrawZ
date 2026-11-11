using ExcalidrawZ.Canvas.Input;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Canvas.Tests;

[TestClass]
public sealed class CanvasKeyboardShortcutsTests
{
    [TestMethod]
    public void AnnotationNumbersFollowMacToolOrderWithoutImageOrFrameTools()
    {
        string[] preferences = ["selection", "rectangle", "diamond", "ellipse", "arrow", "line", "freedraw", "text",
            "image", "eraser", "laser", "lasso", "hand", "frame", "embeddable", "magicframe"];
        var order = CanvasKeyboardShortcuts.GetScreenAnnotationTools(preferences);
        string[] expected = ["selection", "rectangle", "diamond", "ellipse", "arrow", "line", "freedraw", "text",
            "eraser", "laser", "lasso", "hand"];
        CollectionAssert.AreEqual(expected, order.ToArray());
        string[] keys = ["1", "2", "3", "4", "5", "6", "7", "8", "9", "0"];
        for (int index = 0; index < keys.Length; index++)
        {
            Assert.IsTrue(CanvasKeyboardShortcuts.TryGetTool(keys[index], order, out string? tool));
            Assert.AreEqual(order[index], tool);
        }
    }

    [TestMethod]
    public void AnnotationCustomOrderAndLassoExceptionMatchVisibleToolbar()
    {
        string[] preferences = ["image", "text", "lasso", "frame", "rectangle", "eraser", "embeddable", "magicframe"];
        var order = CanvasKeyboardShortcuts.GetScreenAnnotationTools(preferences);
        string[] expected = ["text", "lasso", "rectangle", "eraser"];
        CollectionAssert.AreEqual(expected, order.ToArray());
        Assert.IsTrue(CanvasKeyboardShortcuts.TryGetTool("1", order, out string? tool));
        Assert.AreEqual("text", tool);
        Assert.IsFalse(CanvasKeyboardShortcuts.TryGetTool("2", order, out _));
        Assert.IsTrue(CanvasKeyboardShortcuts.TryGetTool("3", order, out tool));
        Assert.AreEqual("rectangle", tool);
        Assert.IsFalse(CanvasKeyboardShortcuts.TryGetTool("0", order, out _));
    }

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
