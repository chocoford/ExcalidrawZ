using ExcalidrawZ.Canvas.Input;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Canvas.Tests;

[TestClass]
public sealed class PdfPreviewLayoutTests
{
    [TestMethod]
    public void FitPageAccountsForBothDimensions()
    {
        Assert.AreEqual(0.5, PdfPreviewLayout.Fit(1200, 600, 600, 500, PdfPreviewFit.Page));
        Assert.AreEqual(0.25, PdfPreviewLayout.Fit(600, 1200, 600, 300, PdfPreviewFit.Page));
        Assert.AreEqual(1, PdfPreviewLayout.Fit(600, 1200, 600, 300, PdfPreviewFit.Width));
    }

    [TestMethod]
    public void LargeDrawingsFitNarrowViewportsBelowTenPercent()
    {
        double zoom = PdfPreviewLayout.Fit(19200, 9600, 240, 400, PdfPreviewFit.Page);
        Assert.AreEqual(0.0125, zoom);
        Assert.IsTrue(19200 * zoom <= 240);
        Assert.IsTrue(9600 * zoom <= 400);
    }

    [TestMethod]
    public void RasterResolutionFollowsZoomAndDisplayDensity()
    {
        Assert.AreEqual((1200u, 600u), PdfPreviewLayout.RasterSize(1200, 600, 0.5, 2));
        Assert.AreEqual((2400u, 1200u), PdfPreviewLayout.RasterSize(1200, 600, 1, 2));
        Assert.AreEqual((4096u, 2048u), PdfPreviewLayout.RasterSize(1200, 600, 4, 2));
    }

    [TestMethod]
    public void TinyPagesStillProduceNonEmptyImages()
        => Assert.AreEqual((1u, 1u), PdfPreviewLayout.RasterSize(1, 1, 0.01, 1));

    [TestMethod]
    public void ZoomingFromFitKeepsThePageCenterVisible()
    {
        Assert.AreEqual(300, PdfPreviewLayout.CenteredOffset(1200, 600, 0, 0.5, 1));
        Assert.AreEqual(0, PdfPreviewLayout.CenteredOffset(1200, 600, 300, 1, 0.5));
        Assert.AreEqual(900, PdfPreviewLayout.CenteredOffset(1200, 600, 300, 1, 2));
    }

    [TestMethod]
    public void AnUnmeasuredViewportDoesNotProduceInvalidZoom()
        => Assert.AreEqual(1, PdfPreviewLayout.Fit(1200, 600, 0, 0, PdfPreviewFit.Page));

    [TestMethod]
    [DataRow(0, 100)]
    [DataRow(-1, 100)]
    [DataRow(100, 0)]
    [DataRow(double.NaN, 100)]
    public void InvalidPageSizesAreRejected(double width, double height)
        => Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => PdfPreviewLayout.RasterSize(width, height, 1, 1));
}
