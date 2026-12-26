using ExcalidrawZ.Canvas.Input;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Canvas.Tests;

[TestClass]
public sealed class TitleBarDragRegionsTests
{
    [TestMethod]
    [DataRow(1d)]
    [DataRow(1.25d)]
    [DataRow(1.5d)]
    [DataRow(2d)]
    public void CanvasToolsStayInteractiveWhilePaddingGapsAndReservedSpaceRemainDraggable(double scale)
    {
        TitleBarRegion Px(int x, int y, int width, int height) => new((int)(x * scale), (int)(y * scale), (int)(width * scale), (int)(height * scale));
        TitleBarRegion title = Px(8, 0, 1000, 44);
        var regions = TitleBarDragRegions.Create(title, [Px(8, 6, 36, 32), Px(72, 5, 260, 34), Px(410, 5, 34, 34), Px(450, 5, 34, 34)]);
        Assert.IsTrue(regions.Passthrough.Any(rect => rect.Contains((int)(420 * scale), (int)(20 * scale))));
        Assert.IsFalse(regions.Caption.Any(rect => rect.Contains((int)(420 * scale), (int)(20 * scale))));
        Assert.IsTrue(regions.Caption.Any(rect => rect.Contains((int)(447 * scale), (int)(20 * scale))));
        Assert.IsTrue(regions.Caption.Any(rect => rect.Contains((int)(420 * scale), (int)(2 * scale))));
        Assert.IsTrue(regions.Caption.Any(rect => rect.Contains((int)(980 * scale), (int)(20 * scale))));
        foreach (TitleBarRegion caption in regions.Caption)
        foreach (TitleBarRegion button in regions.Passthrough)
        {
            var overlap = caption.Intersect(button);
            Assert.IsTrue(overlap.Width == 0 || overlap.Height == 0);
        }
    }

    [TestMethod]
    public void LeavingCanvasRestoresItsFormerButtonAreasToCaptionAndNeverIncludesSystemButtons()
    {
        TitleBarRegion title = new(8, 0, 1000, 44), menu = new(72, 5, 260, 34), tool = new(410, 5, 34, 34);
        var canvas = TitleBarDragRegions.Create(title, [menu, tool]);
        var home = TitleBarDragRegions.Create(title, [menu]);
        Assert.IsFalse(canvas.Caption.Any(rect => rect.Contains(420, 20)));
        Assert.IsTrue(home.Caption.Any(rect => rect.Contains(420, 20)));
        Assert.IsFalse(home.Caption.Any(rect => rect.Contains(1050, 20)));
    }

    [TestMethod]
    public void ClippingAndOverlappingControlsCannotConsumeTheReservedDragStrip()
    {
        TitleBarRegion title = new(8, 0, 100, 44);
        var regions = TitleBarDragRegions.Create(title, [new(-20, 5, 50, 34), new(20, 5, 20, 34), new(500, 5, 100, 34), new(80, 5, 0, 34)]);
        Assert.IsTrue(regions.Caption.Any(rect => rect.Contains(90, 20)));
        for (int y = 0; y < title.Height; y++)
        for (int x = title.X; x < title.Right; x++)
        {
            bool interactive = regions.Passthrough.Any(rect => rect.Contains(x, y));
            int captionCount = regions.Caption.Count(rect => rect.Contains(x, y));
            Assert.AreEqual(interactive ? 0 : 1, captionCount);
        }
    }
}
