using ExcalidrawZ.Canvas.Bridge;

namespace ExcalidrawZ.Canvas.Tests;

[TestClass]
public sealed class CanvasMenuCommandTests
{
    [TestMethod]
    public void CanvasCommandsRequireASupportedActionAndAFileOrRoomContext()
    {
        foreach (object payload in new object[] { new { command = "undo" }, new { contextId = "file-a", command = "eval" }, new { contextId = "", command = "undo" } })
            Assert.ThrowsExactly<ArgumentException>(() => BridgeJsonCodec.Serialize(
                BridgeMessage.Create(BridgeEvents.PerformCanvasCommand, payload), BridgeDirection.NativeToJavaScript));
        foreach (string context in new[] { "file-a", "room:room-a,key-a" })
        {
            BridgeMessage command = BridgeMessage.Create(BridgeEvents.PerformCanvasCommand, new { contextId = context, command = "undo" });
            string json = BridgeJsonCodec.Serialize(command, BridgeDirection.NativeToJavaScript);
            Assert.IsTrue(BridgeJsonCodec.Deserialize(json, BridgeDirection.NativeToJavaScript).IsSuccess);
            Assert.IsFalse(BridgeJsonCodec.Deserialize(json, BridgeDirection.JavaScriptToNative).IsSuccess);
        }
    }

    [TestMethod]
    public void WindowRequestsAreLimitedToNativeFileActions()
    {
        foreach (string action in new[] { "new-file", "open-file", "save-file", "close-file" })
        {
            BridgeMessage request = BridgeMessage.Create(BridgeEvents.WindowCommandRequested, new { command = action });
            string json = BridgeJsonCodec.Serialize(request, BridgeDirection.JavaScriptToNative);
            Assert.IsTrue(BridgeJsonCodec.Deserialize(json, BridgeDirection.JavaScriptToNative).IsSuccess);
            Assert.IsFalse(BridgeJsonCodec.Deserialize(json, BridgeDirection.NativeToJavaScript).IsSuccess);
        }
        Assert.ThrowsExactly<ArgumentException>(() => BridgeJsonCodec.Serialize(
            BridgeMessage.Create(BridgeEvents.WindowCommandRequested, new { command = "open-url" }), BridgeDirection.JavaScriptToNative));
    }
}
