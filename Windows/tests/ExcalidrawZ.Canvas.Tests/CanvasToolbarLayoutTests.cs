using ExcalidrawZ.Canvas.Input;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Canvas.Tests;

[TestClass]
public sealed class CanvasToolbarLayoutTests
{
    [TestMethod]
    [DataRow(0, 0)]
    [DataRow(299, 0)]
    [DataRow(300, 6)]
    [DataRow(401, 6)]
    [DataRow(402, 9)]
    [DataRow(594, 9)]
    [DataRow(595, 16)]
    [DataRow(2000, 16)]
    public void ChoosesLargestTierThatFits(int width, int expected)
    {
        double[] tools = Enumerable.Repeat(34d, 16).ToArray();
        Assert.AreEqual(expected, CanvasToolbarLayout.GetPrimaryCount(width, tools, 38, 6, 38, 7));
    }

    [TestMethod]
    public void LargerControlsAndExtraChromeReduceTheVisibleTier()
    {
        double[] tools = Enumerable.Repeat(40d, 16).ToArray();
        Assert.AreEqual(6, CanvasToolbarLayout.GetPrimaryCount(402, tools, 38, 6, 38, 7));
        Assert.AreEqual(0, CanvasToolbarLayout.GetPrimaryCount(300, tools, 50, 12, 50, 10));
    }

    [TestMethod]
    [DataRow(344, 0)]
    [DataRow(345, 6)]
    [DataRow(446, 6)]
    [DataRow(447, 9)]
    [DataRow(639, 9)]
    [DataRow(640, 16)]
    public void ReservesIndependentMoreToolsMenuAtEveryTier(int width, int expected)
    {
        double[] tools = Enumerable.Repeat(34d, 16).ToArray();
        Assert.AreEqual(expected, CanvasToolbarLayout.GetPrimaryCount(width, tools, 38, 6, 38, 7, 38));
    }
}
