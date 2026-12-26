using ExcalidrawZ.Canvas.Hosting;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Canvas.Tests;

[TestClass]
public sealed class PdfExportNavigationTests
{
    [TestMethod]
    public void BootstrapCompletionCannotCompleteTheExport()
    {
        PdfExportNavigation navigation = new();
        Assert.IsFalse(navigation.TryStart("about:blank", 1));
        Assert.IsFalse(navigation.IsCurrent(1));
        Assert.IsFalse(navigation.IsCurrent(0));
        Assert.IsTrue(navigation.TryStart(navigation.DocumentUri.AbsoluteUri, 2));
        Assert.IsFalse(navigation.IsCurrent(1));
        Assert.IsTrue(navigation.IsCurrent(2));
    }

    [TestMethod]
    public void LateCompletionsCannotCompleteTheNewNavigation()
    {
        PdfExportNavigation navigation = new();
        Assert.IsTrue(navigation.TryStart(navigation.DocumentUri.AbsoluteUri, 10));
        Assert.IsTrue(navigation.TryStart(navigation.DocumentUri.AbsoluteUri, 11));
        Assert.IsFalse(navigation.IsCurrent(10));
        Assert.IsTrue(navigation.IsCurrent(11));
    }

    [TestMethod]
    public void RepeatedExportsHaveDifferentDocumentAddresses()
    {
        PdfExportNavigation first = new();
        PdfExportNavigation retry = new();
        Assert.AreNotEqual(first.DocumentUri, retry.DocumentUri);
        Assert.IsFalse(retry.TryStart(first.DocumentUri.AbsoluteUri, 42));
        Assert.IsFalse(retry.IsCurrent(42));
    }

    [TestMethod]
    [DataRow("https://example.com/")]
    [DataRow("file:///C:/private.html")]
    [DataRow("data:text/html,private")]
    [DataRow("javascript:alert(1)")]
    public void OtherSourcesAreBlocked(string source)
    {
        PdfExportNavigation navigation = new();
        Assert.IsFalse(navigation.IsDocumentUri(source));
        Assert.IsFalse(navigation.TryStart(source, 3));
        Assert.IsFalse(navigation.IsCurrent(3));
    }

    [TestMethod]
    public void SimilarAddressesCannotReplaceTheGeneratedDocument()
    {
        PdfExportNavigation navigation = new();
        string source = navigation.DocumentUri.AbsoluteUri;
        Assert.IsFalse(navigation.TryStart(source + "?other=1", 4));
        Assert.IsFalse(navigation.TryStart(source + "#other", 4));
        Assert.IsFalse(navigation.TryStart(source.Replace("https:", "http:", StringComparison.Ordinal), 4));
        Assert.IsFalse(navigation.TryStart(source.Replace(".invalid/", ".invalid.evil/", StringComparison.Ordinal), 4));
        Assert.IsFalse(navigation.IsCurrent(4));
    }

    [TestMethod]
    public void BlockedNavigationDoesNotReplaceThePendingExport()
    {
        PdfExportNavigation navigation = new();
        Assert.IsTrue(navigation.TryStart(navigation.DocumentUri.AbsoluteUri, 7));
        Assert.IsFalse(navigation.TryStart("https://example.com/", 8));
        Assert.IsTrue(navigation.IsCurrent(7));
        Assert.IsFalse(navigation.IsCurrent(8));
    }
}
