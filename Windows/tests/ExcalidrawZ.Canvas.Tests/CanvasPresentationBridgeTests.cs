using ExcalidrawZ.Canvas.Bridge;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Canvas.Tests;

[TestClass]
public sealed class CanvasPresentationBridgeTests
{
    [TestMethod]
    public void PresentationCommandsRequireContextAndOnlyTravelToJavaScript()
    {
        var request = BridgeMessage.Create(BridgeEvents.RequestPresentationFrames, new { contextId = "file-a" });
        Assert.IsNotNull(BridgeJsonCodec.Serialize(request, BridgeDirection.NativeToJavaScript));
        Assert.ThrowsExactly<ArgumentException>(() => BridgeJsonCodec.Serialize(request, BridgeDirection.JavaScriptToNative));
        Assert.ThrowsExactly<ArgumentException>(() => BridgeJsonCodec.Serialize(BridgeMessage.Create(BridgeEvents.RequestPresentationFrames, new { }), BridgeDirection.NativeToJavaScript));
    }
    [TestMethod]
    public void FramePreviewsRequireFrameRenderIdentityAndAnExplicitTheme()
    {
        Assert.IsNotNull(BridgeJsonCodec.Serialize(BridgeMessage.Create(BridgeEvents.RequestPresentationPreview,
            new { contextId = "file-a", frameId = "frame", renderKey = new string('a', 64), theme = "dark" }), BridgeDirection.NativeToJavaScript));
        Assert.ThrowsExactly<ArgumentException>(() => BridgeJsonCodec.Serialize(BridgeMessage.Create(BridgeEvents.RequestPresentationPreview,
            new { contextId = "file-a", frameId = "frame", theme = "dark" }), BridgeDirection.NativeToJavaScript));
    }
    [TestMethod]
    public void FrameMetadataRequiresCorrelationAndUniqueValidFrames()
    {
        var frames = new[] { new { id = "frame", title = "Slide", renderKey = new string('a', 64) } };
        Assert.IsNotNull(BridgeJsonCodec.Serialize(BridgeMessage.Create(BridgeEvents.PresentationFrames, new { contextId = "a", frames }, Guid.NewGuid().ToString()), BridgeDirection.JavaScriptToNative));
        Assert.ThrowsExactly<ArgumentException>(() => BridgeJsonCodec.Serialize(BridgeMessage.Create(BridgeEvents.PresentationFrames, new { contextId = "a", frames }), BridgeDirection.JavaScriptToNative));
        Assert.ThrowsExactly<ArgumentException>(() => BridgeJsonCodec.Serialize(BridgeMessage.Create(BridgeEvents.PresentationFrames, new { contextId = "a", frames = new[] { frames[0], frames[0] } }, Guid.NewGuid().ToString()), BridgeDirection.JavaScriptToNative));
    }
}
