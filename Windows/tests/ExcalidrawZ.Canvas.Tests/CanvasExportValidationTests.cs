using System.Text.Json;
using ExcalidrawZ.Canvas.Bridge;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Canvas.Tests;

[TestClass]
public sealed class CanvasExportValidationTests
{
    [TestMethod]
    [DataRow("png")]
    [DataRow("svg")]
    public void ImageRequestsRoundTripThroughTheNativeBridge(string format)
    {
        var message = BridgeMessage.Create(BridgeEvents.RequestExport, new
        {
            contextId = "file-a", format, theme = "dark", withBackground = false, embedScene = true, scale = 3,
            document = new { elements = Array.Empty<object>(), files = new { } },
        });
        string json = BridgeJsonCodec.Serialize(message, BridgeDirection.NativeToJavaScript);
        Assert.IsTrue(BridgeJsonCodec.Deserialize(json, BridgeDirection.NativeToJavaScript).IsSuccess);
    }

    [TestMethod]
    public void SnapshotRequestNeedsOnlyContextAndFormat()
    {
        var message = BridgeMessage.Create(BridgeEvents.RequestExport, new { contextId = "room:abc", format = "snapshot" });
        Assert.IsNotNull(BridgeJsonCodec.Serialize(message, BridgeDirection.NativeToJavaScript));
    }

    [TestMethod]
    [DataRow("0")]
    [DataRow("4")]
    [DataRow("1.5")]
    [DataRow("\"3\"")]
    [DataRow("null")]
    public void InvalidScalesAreRejectedWithoutThrowing(string scale)
    {
        using JsonDocument document = JsonDocument.Parse("{\"contextId\":\"file-a\",\"format\":\"png\",\"theme\":\"light\",\"withBackground\":true,\"embedScene\":false,\"document\":{\"elements\":[]},\"scale\":" + scale + "}");
        Assert.IsNotNull(CanvasExportValidation.ValidateRequest(document.RootElement));
    }

    [TestMethod]
    [DataRow("snapshot", "{\"document\":{\"elements\":[]}}")]
    [DataRow("png", "{\"blobData\":\"eA==\"}")]
    [DataRow("svg", "{\"svg\":\"<svg/>\"}")]
    public void ExportResponsesRequireTheirDataAndCorrelation(string format, string data)
    {
        using var payload = JsonDocument.Parse("{\"contextId\":\"file-a\",\"format\":\"" + format + "\"," + data[1..]);
        var message = BridgeMessage.Create(BridgeEvents.DocumentExport, payload.RootElement);
        Assert.ThrowsExactly<ArgumentException>(() => BridgeJsonCodec.Serialize(message, BridgeDirection.JavaScriptToNative));
        message = message with { CorrelationId = Guid.NewGuid().ToString("D") };
        Assert.IsNotNull(BridgeJsonCodec.Serialize(message, BridgeDirection.JavaScriptToNative));
    }

    [TestMethod]
    public void ExportEventsCannotBeSentInTheWrongDirection()
    {
        var message = BridgeMessage.Create(BridgeEvents.ExportRequested, new { });
        Assert.ThrowsExactly<ArgumentException>(() => BridgeJsonCodec.Serialize(message, BridgeDirection.NativeToJavaScript));
    }
}
