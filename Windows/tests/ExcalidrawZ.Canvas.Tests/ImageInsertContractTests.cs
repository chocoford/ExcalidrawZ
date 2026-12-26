using System.Text.Json.Nodes;
using ExcalidrawZ.Canvas.Bridge;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Canvas.Tests;

[TestClass]
public sealed class ImageInsertContractTests
{
    private static JsonObject Image() => new() { ["fileName"] = "cover.png", ["mimeType"] = "image/png", ["base64"] = "eA==" };
    private static string Serialize(JsonArray images, string context = "file-a") => BridgeJsonCodec.Serialize(BridgeMessage.Create(BridgeEvents.InsertContent,
        new JsonObject { ["kind"] = "images", ["contextId"] = context, ["images"] = images }), BridgeDirection.NativeToJavaScript);

    [TestMethod]
    public void NativeImagesRoundTripWithTheirFileNamesTypesAndData()
    {
        var svg = Image(); svg["fileName"] = "drawing.svg"; svg["mimeType"] = "image/svg+xml";
        var json = Serialize(new JsonArray(Image(), svg));
        Assert.IsTrue(BridgeJsonCodec.Deserialize(json, BridgeDirection.NativeToJavaScript).IsSuccess);
        Assert.IsFalse(BridgeJsonCodec.Deserialize(json, BridgeDirection.JavaScriptToNative).IsSuccess);
    }
    [TestMethod]
    public void RejectsEmptyOrOversizedBatchesAndMissingContext()
    {
        Assert.ThrowsExactly<ArgumentException>(() => Serialize(new JsonArray()));
        JsonArray images = []; for (int i = 0; i < 21; i++) images.Add(Image());
        Assert.ThrowsExactly<ArgumentException>(() => Serialize(images));
        Assert.ThrowsExactly<ArgumentException>(() => Serialize(new JsonArray(Image()), ""));
    }
    [TestMethod]
    public void RejectsUnsupportedTypesMissingDataAndOversizedImages()
    {
        var invalid = Image(); invalid["mimeType"] = "application/pdf";
        Assert.ThrowsExactly<ArgumentException>(() => Serialize(new JsonArray(invalid)));
        invalid = Image(); invalid["base64"] = "";
        Assert.ThrowsExactly<ArgumentException>(() => Serialize(new JsonArray(invalid)));
        invalid = Image(); invalid["base64"] = new string('x', 27_962_029);
        Assert.ThrowsExactly<ArgumentException>(() => Serialize(new JsonArray(invalid)));
    }
}
