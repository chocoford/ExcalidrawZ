using System.Text.Json.Nodes;
using ExcalidrawZ.Canvas.Bridge;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Canvas.Tests;

[TestClass]
public sealed class CanvasLibraryContractTests
{
    private static JsonObject Payload() => JsonNode.Parse("""
        {"contextId":"file-a","kind":"libraryItem","elements":[
          {"id":"shape","type":"rectangle","x":10,"y":20,"width":30,"height":40}],
         "position":{"x":100,"y":120},"files":{}}
        """)!.AsObject();

    [TestMethod]
    public void LibraryInsertionRoundTripsWithOptionalFilesAndDropPosition()
    {
        var payload = Payload();
        string json = BridgeJsonCodec.Serialize(BridgeMessage.Create(BridgeEvents.InsertContent, payload), BridgeDirection.NativeToJavaScript);
        Assert.IsTrue(BridgeJsonCodec.Deserialize(json, BridgeDirection.NativeToJavaScript).IsSuccess);
        payload.Remove("position"); payload.Remove("files");
        Assert.IsNotNull(BridgeJsonCodec.Serialize(BridgeMessage.Create(BridgeEvents.InsertContent, payload), BridgeDirection.NativeToJavaScript));
    }

    [TestMethod]
    [DataRow("elements", "[]")]
    [DataRow("elements", "[{}]")]
    [DataRow("files", "[]")]
    [DataRow("position", "{\"x\":\"bad\",\"y\":0}")]
    public void InvalidLibraryPayloadsAreRejected(string key, string value)
    {
        var payload = Payload();
        payload[key] = JsonNode.Parse(value);
        Assert.ThrowsExactly<ArgumentException>(() => BridgeJsonCodec.Serialize(
            BridgeMessage.Create(BridgeEvents.InsertContent, payload), BridgeDirection.NativeToJavaScript));
    }

    [TestMethod]
    public void DuplicateElementIdsAreRejected()
    {
        var payload = Payload();
        var elements = payload["elements"]!.AsArray();
        elements.Add(elements[0]!.DeepClone());
        Assert.ThrowsExactly<ArgumentException>(() => BridgeJsonCodec.Serialize(
            BridgeMessage.Create(BridgeEvents.InsertContent, payload), BridgeDirection.NativeToJavaScript));
    }

    [TestMethod]
    public void BoundPreviewUsesOptionalBooleanFlag()
    {
        JsonObject payload = new() { ["document"] = new JsonObject(), ["theme"] = "dark", ["fitToElements"] = true };
        Assert.IsNotNull(BridgeJsonCodec.Serialize(BridgeMessage.Create(BridgeEvents.RequestPreview, payload), BridgeDirection.NativeToJavaScript));
        payload["fitToElements"] = "yes";
        Assert.ThrowsExactly<ArgumentException>(() => BridgeJsonCodec.Serialize(
            BridgeMessage.Create(BridgeEvents.RequestPreview, payload), BridgeDirection.NativeToJavaScript));
    }
}
