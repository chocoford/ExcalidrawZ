using System.Text.Json.Nodes;
using ExcalidrawZ.Canvas.Bridge;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Canvas.Tests;

[TestClass]
public sealed class MathInsertContractTests
{
    private static JsonObject Formula() => new() { ["workspace"] = "formula", ["source"] = @"\frac{a}{b}", ["color"] = "#e03131" };
    private static JsonObject Plot() => new()
    {
        ["workspace"] = "function", ["expressions"] = new JsonArray(new JsonObject { ["expression"] = "y = x", ["colorHex"] = "#1971c2" }),
        ["xMin"] = -10, ["xMax"] = 10, ["yMin"] = -10, ["yMax"] = 10, ["xLabel"] = "x", ["yLabel"] = "y", ["showGrid"] = true,
    };
    private static JsonObject MathImage() => new()
    {
        ["svg"] = "<svg xmlns=\"http://www.w3.org/2000/svg\"/>", ["latex"] = "x", ["renderer"] = "mathjax", ["width"] = 30, ["height"] = 20,
    };
    private static void Valid(string name, JsonObject payload, BridgeDirection direction = BridgeDirection.NativeToJavaScript, string? correlation = null)
        => Assert.IsTrue(BridgeJsonCodec.Deserialize(BridgeJsonCodec.Serialize(BridgeMessage.Create(name, payload, correlation), direction), direction).IsSuccess);
    private static void Invalid(JsonObject payload) => Assert.ThrowsExactly<ArgumentException>(() =>
        BridgeJsonCodec.Serialize(BridgeMessage.Create(BridgeEvents.RequestMathPreview, payload), BridgeDirection.NativeToJavaScript));

    [TestMethod]
    public void BothWorkspacesPreviewWithoutAnActiveDocument()
    {
        Valid(BridgeEvents.RequestMathPreview, Formula());
        Valid(BridgeEvents.RequestMathPreview, Plot());
        Valid(BridgeEvents.MathPreview, new JsonObject { ["blobData"] = "eA==", ["math"] = MathImage() }, BridgeDirection.JavaScriptToNative, Guid.NewGuid().ToString("D"));
        Assert.ThrowsExactly<ArgumentException>(() => BridgeJsonCodec.Serialize(BridgeMessage.Create(BridgeEvents.MathPreview,
            new JsonObject { ["blobData"] = "eA==", ["math"] = MathImage() }), BridgeDirection.JavaScriptToNative));
    }
    [TestMethod]
    public void FormulaRequiresBoundedSourceAndARealColor()
    {
        foreach (var source in new[] { " ", new string('x', 100_001) }) { var request = Formula(); request["source"] = source; Invalid(request); }
        foreach (var color in new[] { "red", "#xyzxyz", "#1234567" }) { var request = Formula(); request["color"] = color; Invalid(request); }
    }
    [TestMethod]
    public void PlotRequiresOrderedBoundsValidFunctionsAndSettings()
    {
        var bounds = Plot(); bounds["xMax"] = -10; Invalid(bounds);
        bounds = Plot(); bounds["yMin"] = -1_000_001; Invalid(bounds);
        bounds = Plot(); bounds["xMin"] = "NaN"; Invalid(bounds);
        var empty = Plot(); empty["expressions"] = new JsonArray(); Invalid(empty);
        var invalid = Plot(); invalid["expressions"]![0]!["colorHex"] = "purple"; Invalid(invalid);
        invalid = Plot(); invalid["backgroundColor"] = 2; Invalid(invalid);
        invalid = Plot(); invalid["showGrid"] = "yes"; Invalid(invalid);
    }
    [TestMethod]
    public void MathInsertionPreservesSvgSourceRendererAndDimensions()
    {
        Valid(BridgeEvents.InsertContent, new JsonObject { ["kind"] = "math", ["contextId"] = "file-a", ["math"] = MathImage() });
        foreach (string key in new[] { "svg", "latex", "renderer", "width", "height" })
        {
            var math = MathImage(); math.Remove(key);
            Assert.ThrowsExactly<ArgumentException>(() => BridgeJsonCodec.Serialize(BridgeMessage.Create(BridgeEvents.InsertContent,
                new JsonObject { ["kind"] = "math", ["contextId"] = "file-a", ["math"] = math }), BridgeDirection.NativeToJavaScript));
        }
    }
}
