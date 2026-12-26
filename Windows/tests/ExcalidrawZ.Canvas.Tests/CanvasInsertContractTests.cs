using System.Text.Json.Nodes;
using ExcalidrawZ.Canvas.Bridge;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Canvas.Tests;

[TestClass]
public sealed class CanvasInsertContractTests
{
    [TestMethod]
    [DataRow("mermaid")]
    [DataRow("latex")]
    public void ExpressionsRoundTrip(string kind)
    {
        var message = BridgeMessage.Create(BridgeEvents.InsertContent, new { contextId = "file-a", kind, source = "x" });
        string json = BridgeJsonCodec.Serialize(message, BridgeDirection.NativeToJavaScript);
        Assert.IsTrue(BridgeJsonCodec.Deserialize(json, BridgeDirection.NativeToJavaScript).IsSuccess);
        Assert.IsFalse(BridgeJsonCodec.Deserialize(json, BridgeDirection.JavaScriptToNative).IsSuccess);
    }

    [TestMethod]
    [DataRow("contextId", "")]
    [DataRow("source", " ")]
    [DataRow("kind", "script")]
    public void RejectsMalformedInsertions(string key, string value)
    {
        JsonObject payload = new() { ["contextId"] = "file-a", ["kind"] = "mermaid", ["source"] = "graph TD" };
        payload[key] = value;
        Assert.ThrowsExactly<ArgumentException>(() => BridgeJsonCodec.Serialize(
            BridgeMessage.Create(BridgeEvents.InsertContent, payload), BridgeDirection.NativeToJavaScript));
    }

    [TestMethod]
    public void RejectsOversizedExpressions()
    {
        var message = BridgeMessage.Create(BridgeEvents.InsertContent,
            new { contextId = "file-a", kind = "latex", source = new string('x', 100_001) });
        Assert.ThrowsExactly<ArgumentException>(() => BridgeJsonCodec.Serialize(message, BridgeDirection.NativeToJavaScript));
    }

    [TestMethod]
    public void ValidatesPdfModes()
    {
        var viewer = BridgeMessage.Create(BridgeEvents.InsertContent,
            new { contextId = "file-a", kind = "pdfViewer", base64 = "JVBERg==", totalPages = 2 });
        Assert.IsNotNull(BridgeJsonCodec.Serialize(viewer, BridgeDirection.NativeToJavaScript));
        var tiles = BridgeMessage.Create(BridgeEvents.InsertContent, new
        {
            contextId = "file-a", kind = "pdfTiles", direction = "vertical", itemsPerLine = 2,
            pages = new[] { new { imageData = "data:image/png;base64,eA==", width = 400, height = 600 } },
        });
        Assert.IsNotNull(BridgeJsonCodec.Serialize(tiles, BridgeDirection.NativeToJavaScript));
        var invalid = BridgeMessage.Create(BridgeEvents.InsertContent, new
        {
            contextId = "file-a", kind = "pdfTiles", direction = "vertical", itemsPerLine = 0, pages = Array.Empty<object>(),
        });
        Assert.ThrowsExactly<ArgumentException>(() => BridgeJsonCodec.Serialize(invalid, BridgeDirection.NativeToJavaScript));
    }

    [TestMethod]
    public void AcknowledgementRequiresCorrelationId()
    {
        var message = BridgeMessage.Create(BridgeEvents.ContentInserted, new { contextId = "file-a" });
        Assert.ThrowsExactly<ArgumentException>(() => BridgeJsonCodec.Serialize(message, BridgeDirection.JavaScriptToNative));
    }

    [TestMethod]
    public void MermaidPreviewUsesAReadOnlyRequestWithoutAnActiveDocument()
    {
        var request = BridgeMessage.Create(BridgeEvents.RequestMermaidPreview, new { source = "flowchart TD\n A-->B" });
        Assert.IsNotNull(BridgeJsonCodec.Serialize(request, BridgeDirection.NativeToJavaScript));
        Assert.ThrowsExactly<ArgumentException>(() => BridgeJsonCodec.Serialize(request, BridgeDirection.JavaScriptToNative));
        var response = BridgeMessage.Create(BridgeEvents.MermaidPreview, new { blobData = "eA==" }, request.MessageId);
        Assert.IsNotNull(BridgeJsonCodec.Serialize(response, BridgeDirection.JavaScriptToNative));
        Assert.ThrowsExactly<ArgumentException>(() => BridgeJsonCodec.Serialize(response, BridgeDirection.NativeToJavaScript));
    }

    [TestMethod]
    public void MermaidPreviewRejectsMissingCorrelationAndOversizedOrEmptyContent()
    {
        Assert.ThrowsExactly<ArgumentException>(() => BridgeJsonCodec.Serialize(
            BridgeMessage.Create(BridgeEvents.MermaidPreview, new { blobData = "eA==" }), BridgeDirection.JavaScriptToNative));
        foreach (string source in new[] { " ", new string('x', 100_001) })
            Assert.ThrowsExactly<ArgumentException>(() => BridgeJsonCodec.Serialize(
                BridgeMessage.Create(BridgeEvents.RequestMermaidPreview, new { source }), BridgeDirection.NativeToJavaScript));
        Assert.ThrowsExactly<ArgumentException>(() => BridgeJsonCodec.Serialize(
            BridgeMessage.Create(BridgeEvents.MermaidPreview, new { blobData = "" }, "request"), BridgeDirection.JavaScriptToNative));
    }

    [TestMethod]
    public void DroppedPdfHasAContextAndFinitePositionAndOnlyTravelsToNative()
    {
        var request = BridgeMessage.Create(BridgeEvents.PdfDropRequested,
            new { contextId = "file-a", fileName = "Document.pdf", base64 = "JVBERg==", sceneX = -12.5, sceneY = 24 });
        Assert.IsNotNull(BridgeJsonCodec.Serialize(request, BridgeDirection.JavaScriptToNative));
        Assert.ThrowsExactly<ArgumentException>(() => BridgeJsonCodec.Serialize(request, BridgeDirection.NativeToJavaScript));
        Assert.ThrowsExactly<ArgumentException>(() => BridgeJsonCodec.Serialize(BridgeMessage.Create(BridgeEvents.PdfDropRequested,
            new { contextId = "file-a", fileName = "Document.pdf", base64 = "JVBERg==", sceneX = "NaN", sceneY = 24 }), BridgeDirection.JavaScriptToNative));
        Assert.ThrowsExactly<ArgumentException>(() => BridgeJsonCodec.Serialize(BridgeMessage.Create(BridgeEvents.InsertContent,
            new { contextId = "file-a", kind = "pdfViewer", base64 = "JVBERg==", totalPages = 1, position = new { x = "bad", y = 0 } }), BridgeDirection.NativeToJavaScript));
    }
}
