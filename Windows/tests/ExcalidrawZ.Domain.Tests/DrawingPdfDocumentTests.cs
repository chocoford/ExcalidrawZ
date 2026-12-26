using System.Xml;
using ExcalidrawZ.Domain.Documents;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Domain.Tests;

[TestClass]
public sealed class DrawingPdfDocumentTests
{
    [TestMethod]
    public void PdfPageFitsTheDrawingAndPreservesVectorContent()
    {
        var document = DrawingPdfDocument.FromSvg("<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 960 480'><path d='M0 0L10 10'/></svg>");
        Assert.AreEqual(10, document.WidthInches);
        Assert.AreEqual(5, document.HeightInches);
        StringAssert.Contains(document.Html, "<path");
        StringAssert.Contains(document.Html, "default-src 'none'");
        StringAssert.Contains(document.Html, "font-src data:");
    }

    [TestMethod]
    public void VeryLargePagesAreReducedProportionally()
    {
        var document = DrawingPdfDocument.FromSvg("<svg viewBox='0 0 38400 19200'/>");
        Assert.AreEqual(200, document.WidthInches);
        Assert.AreEqual(100, document.HeightInches);
    }

    [TestMethod]
    [DataRow(DrawingPdfPaper.A4, 210 / 25.4, 297 / 25.4)]
    [DataRow(DrawingPdfPaper.A3, 297 / 25.4, 420 / 25.4)]
    [DataRow(DrawingPdfPaper.Letter, 8.5, 11)]
    [DataRow(DrawingPdfPaper.Legal, 8.5, 14)]
    public void StandardPaperFitsTheEntireDrawingOnOnePage(DrawingPdfPaper paper, double width, double height)
    {
        var document = DrawingPdfDocument.FromSvg("<svg viewBox='0 0 2000 1000'><path d='M0 0L2000 1000'/></svg>", new(Paper: paper));
        Assert.AreEqual(width, document.WidthInches, 0.00001);
        Assert.AreEqual(height, document.HeightInches, 0.00001);
        Assert.AreEqual(1, document.PageCount);
        StringAssert.Contains(document.Html, "left: 0.5in; top: 0.5in");
        StringAssert.Contains(document.Html, "<path");
    }

    [TestMethod]
    public void LandscapeSwapsPaperDimensionsAndUsesTheSelectedMargins()
    {
        var document = DrawingPdfDocument.FromSvg("<svg viewBox='0 0 960 480'/>",
            new(Paper: DrawingPdfPaper.Letter, Orientation: DrawingPdfOrientation.Landscape, MarginInches: 0.25));
        Assert.AreEqual(11, document.WidthInches);
        Assert.AreEqual(8.5, document.HeightInches);
        StringAssert.Contains(document.Html, "left: 0.25in; top: 0.25in; width: 1008px; height: 768px");
        StringAssert.Contains(document.Html, "left:0px;top:132px;width:1008px;height:504px");
    }

    [TestMethod]
    public void TilesCoverTheEntireDrawingInReadingOrderWithoutEmptyBoundaryPages()
    {
        var document = DrawingPdfDocument.FromSvg("<svg viewBox='0 0 1440 1920'/>",
            new(Paper: DrawingPdfPaper.Letter, Pagination: DrawingPdfPagination.Tile));
        Assert.AreEqual(2, document.PageColumns);
        Assert.AreEqual(2, document.PageRows);
        Assert.AreEqual(4, document.PageCount);
        string[] pages = document.Html.Split("<section class=\"page\">");
        Assert.HasCount(5, pages);
        StringAssert.Contains(pages[1], "left:0px;top:0px;width:1440px;height:1920px");
        StringAssert.Contains(pages[2], "left:-720px;top:0px");
        StringAssert.Contains(pages[3], "left:0px;top:-960px");
        StringAssert.Contains(pages[4], "left:-720px;top:-960px");
    }

    [TestMethod]
    [DataRow(50, 1)]
    [DataRow(100, 4)]
    [DataRow(200, 16)]
    public void TileScaleControlsActualOutputSizeAndPageCount(double scale, int pageCount)
    {
        var document = DrawingPdfDocument.FromSvg("<svg viewBox='0 0 1440 1920'/>",
            new(Paper: DrawingPdfPaper.Letter, Pagination: DrawingPdfPagination.Tile, ScalePercent: scale));
        Assert.AreEqual(pageCount, document.PageCount);
    }

    [TestMethod]
    public void DrawingSizeRetainsTheOriginalProportionsWithoutMarginsOrPagination()
    {
        var document = DrawingPdfDocument.FromSvg("<svg viewBox='0 0 960 480'/>",
            new(Paper: DrawingPdfPaper.Drawing, Pagination: DrawingPdfPagination.Tile, MarginInches: 0.5));
        Assert.AreEqual(10, document.WidthInches);
        Assert.AreEqual(5, document.HeightInches);
        Assert.AreEqual(1, document.PageCount);
        StringAssert.Contains(document.Html, "left: 0in; top: 0in; width: 960px; height: 480px");
    }

    [TestMethod]
    public void TilesShareOneVectorSourceAndEmbeddedResource()
    {
        var document = DrawingPdfDocument.FromSvg("""
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="-100 -200 1440 1920">
              <defs><clipPath id="frame"><rect x="-100" y="-200" width="1440" height="1920" /></clipPath></defs>
              <g clip-path="url(#frame)"><image href="data:image/png;base64,AAAA" /></g>
            </svg>
            """, new(Paper: DrawingPdfPaper.Letter, Pagination: DrawingPdfPagination.Tile));
        Assert.AreEqual(4, document.PageCount);
        Assert.HasCount(2, document.Html.Split("data:image/png"));
        Assert.HasCount(5, document.Html.Split("<use "));
        StringAssert.Contains(document.Html, "viewBox=\"-100 -200 1440 1920\"");
        StringAssert.Contains(document.Html, "clip-path=\"url(#frame)\"");
    }

    [TestMethod]
    public void UnreasonableTileCountsAreRejectedBeforeBuildingTheDocument()
        => Assert.ThrowsExactly<InvalidDataException>(() => DrawingPdfDocument.FromSvg("<svg viewBox='0 0 1000000 1000000'/>",
            new(Pagination: DrawingPdfPagination.Tile)));

    [TestMethod]
    [DataRow(-1, 100)]
    [DataRow(double.NaN, 100)]
    [DataRow(20, 100)]
    [DataRow(0.5, 0)]
    [DataRow(0.5, double.NaN)]
    [DataRow(0.5, double.PositiveInfinity)]
    public void InvalidPageSettingsAreRejected(double margin, double scale)
        => Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => DrawingPdfDocument.FromSvg("<svg viewBox='0 0 100 100'/>",
            new(MarginInches: margin, ScalePercent: scale)));

    [TestMethod]
    public void FrameClippingDoesNotTurnItsContentsIntoUnknownHtmlTags()
    {
        var document = DrawingPdfDocument.FromSvg("""
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 400 300">
              <defs><clipPath id="frame"><rect width="400" height="300" /></clipPath></defs>
              <g xmlns:ns1="http://www.w3.org/2000/svg" ns1:clip-path="url(#frame)">
                <g><path d="M10 10L100 100" /><text x="20" y="40">Frame contents</text></g>
              </g>
            </svg>
            """);
        StringAssert.Contains(document.Html, "<g clip-path=\"url(#frame)\">");
        StringAssert.Contains(document.Html, "<path d=\"M10 10L100 100\"");
        StringAssert.Contains(document.Html, "<text x=\"20\" y=\"40\">Frame contents</text>");
        Assert.DoesNotContain("ns1:", document.Html);
    }

    [TestMethod]
    public void PrefixedSvgUsesTheDefaultNamespaceWhilePreservingImagesAndXmlAttributes()
    {
        var document = DrawingPdfDocument.FromSvg("""
            <s:svg xmlns:s="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" viewBox="0 0 100 100">
              <s:g s:clip-path="url(#frame)" xml:space="preserve">
                <s:image xlink:href="data:image/png;base64,AAAA" width="50" height="50" />
                <s:path d="M0 0L50 50" />
              </s:g>
            </s:svg>
            """);
        StringAssert.Contains(document.Html, "xmlns=\"http://www.w3.org/2000/svg\"");
        StringAssert.Contains(document.Html, "<path d=\"M0 0L50 50\"");
        StringAssert.Contains(document.Html, "xml:space=\"preserve\"");
        StringAssert.Contains(document.Html, "xlink:href=\"data:image/png;base64,AAAA\"");
        Assert.DoesNotContain("<s:", document.Html);
        Assert.DoesNotContain("s:clip-path", document.Html);
    }

    [TestMethod]
    public void StandardPresentationAttributesTakePrecedenceOverNamespacedDuplicates()
    {
        var document = DrawingPdfDocument.FromSvg("""
            <svg xmlns="http://www.w3.org/2000/svg" xmlns:s="http://www.w3.org/2000/svg" viewBox="0 0 100 100">
              <g clip-path="url(#correct)" s:clip-path="url(#other)"><path d="M0 0L50 50" /></g>
            </svg>
            """);
        StringAssert.Contains(document.Html, "clip-path=\"url(#correct)\"");
        Assert.DoesNotContain("url(#other)", document.Html);
        Assert.DoesNotContain("<s:", document.Html);
    }

    [TestMethod]
    [DataRow("0 0 0 10")]
    [DataRow("0 0 -1 10")]
    [DataRow("0 0 NaN 10")]
    [DataRow("0 0 Infinity 10")]
    [DataRow("0 0 100")]
    [DataRow("NaN 0 100 100")]
    public void InvalidDimensionsAreRejected(string viewBox) => Assert.ThrowsExactly<InvalidDataException>(() => DrawingPdfDocument.FromSvg($"<svg viewBox='{viewBox}'/>"));

    [TestMethod]
    public void ExternalEntitiesAreProhibited() => Assert.ThrowsExactly<XmlException>(() =>
        DrawingPdfDocument.FromSvg("<!DOCTYPE svg [<!ENTITY external SYSTEM 'file:///secret'>]><svg viewBox='0 0 100 100'>&external;</svg>"));

    [TestMethod]
    public void NonSvgSourcesAreRejected() => Assert.ThrowsExactly<InvalidDataException>(() => DrawingPdfDocument.FromSvg("<html/>"));
}
