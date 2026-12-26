using ExcalidrawZ.Canvas.Input;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Canvas.Tests;

[TestClass]
public sealed class PdfInsertLayoutTests
{
    private static readonly PdfInsertPageSize[] Pages = [new(600, 800), new(800, 600), new(600, 900), new(600, 600)];

    [TestMethod]
    public void ViewerPreviewsAllPagesInOrderWithTheirOriginalProportions()
    {
        var layout = PdfInsertLayout.Arrange(Pages, PdfInsertMode.Viewer, PdfInsertDirection.Vertical, 1, 600, 500);
        Assert.HasCount(4, layout.Pages);
        for (int index = 0; index < Pages.Length; index++)
        {
            var page = layout.Pages[index];
            Assert.AreEqual(Pages[index].Height / Pages[index].Width, page.Height / page.Width, 0.00001);
            Assert.AreEqual(300, page.X + page.Width / 2, 0.00001);
            if (index > 0) Assert.IsTrue(page.Y > layout.Pages[index - 1].Y + layout.Pages[index - 1].Height);
        }
        Assert.IsTrue(layout.Height > 500);
    }

    [TestMethod]
    public void VerticalTilesFillColumnsBeforeContinuingRight()
    {
        var layout = PdfInsertLayout.Arrange(Pages, PdfInsertMode.Tiles, PdfInsertDirection.Vertical, 2, 600, 500);
        Assert.AreEqual(layout.Pages[0].X, layout.Pages[1].X);
        Assert.IsTrue(layout.Pages[1].Y > layout.Pages[0].Y + layout.Pages[0].Height);
        Assert.IsTrue(layout.Pages[2].X > layout.Pages[0].X + layout.Pages[0].Width);
        Assert.AreEqual(layout.Pages[0].Y, layout.Pages[2].Y);
        Assert.AreEqual(layout.Pages[2].X, layout.Pages[3].X);
    }

    [TestMethod]
    public void HorizontalTilesWrapBelowTheTallestPageInEachRow()
    {
        var layout = PdfInsertLayout.Arrange(Pages, PdfInsertMode.Tiles, PdfInsertDirection.Horizontal, 2, 600, 500);
        Assert.AreEqual(layout.Pages[0].Y, layout.Pages[1].Y);
        Assert.IsTrue(layout.Pages[1].X > layout.Pages[0].X + layout.Pages[0].Width);
        Assert.AreEqual(layout.Pages[0].X, layout.Pages[2].X);
        Assert.IsTrue(layout.Pages[2].Y > Math.Max(layout.Pages[0].Y + layout.Pages[0].Height, layout.Pages[1].Y + layout.Pages[1].Height));
    }

    [TestMethod]
    public void NarrowPreviewsStillProvideScrollableReadablePages()
    {
        var layout = PdfInsertLayout.Arrange(Enumerable.Repeat(new PdfInsertPageSize(600, 800), 25).ToArray(),
            PdfInsertMode.Tiles, PdfInsertDirection.Horizontal, 10, 232, 240);
        Assert.IsTrue(layout.Width > 232);
        Assert.IsTrue(layout.Pages.All(page => page.Width >= 48));
        Assert.IsTrue(layout.Pages.All(page => page.X >= 0 && page.Y >= 0 && page.X + page.Width <= layout.Width && page.Y + page.Height <= layout.Height));
    }

    [TestMethod]
    public void ViewerSupportsMorePagesThanTiledInsertion()
    {
        var pages = Enumerable.Repeat(new PdfInsertPageSize(600, 800), 101).ToArray();
        Assert.IsNotNull(PdfInsertLayout.ValidateTiles(pages, 1));
        Assert.HasCount(101, PdfInsertLayout.Arrange(pages, PdfInsertMode.Viewer, PdfInsertDirection.Vertical, 1, 600, 500).Pages);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1.5)]
    [DataRow(11)]
    [DataRow(double.NaN)]
    public void InvalidWrappingCannotBeInserted(double count) => Assert.IsNotNull(PdfInsertLayout.ValidateTiles(Pages, count));

    [TestMethod]
    public void TileValidationRejectsUnsupportedDimensionsAndAcceptsMixedPaperSizes()
    {
        Assert.IsNull(PdfInsertLayout.ValidateTiles(Pages, 2));
        Assert.IsNotNull(PdfInsertLayout.ValidateTiles([new(1, 100)], 1));
        Assert.IsNotNull(PdfInsertLayout.ValidateTiles([new(0, 100)], 1));
        Assert.IsNotNull(PdfInsertLayout.ValidateTiles([], 1));
    }
}
