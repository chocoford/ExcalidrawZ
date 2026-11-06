using ExcalidrawZ.Canvas.Bridge;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Canvas.Tests;

[TestClass]
public sealed class BridgeJsonCodecTests
{
    [TestMethod]
    public void CollaborationProfileUsesAValidatedNativeCommand()
    {
        BridgeMessage command = BridgeMessage.Create(BridgeEvents.SetCollaborationProfile,
            new { username = "A \"quoted\" name 雪" });
        string json = BridgeJsonCodec.Serialize(command, BridgeDirection.NativeToJavaScript);
        BridgeParseResult result = BridgeJsonCodec.Deserialize(json, BridgeDirection.NativeToJavaScript);
        Assert.IsTrue(result.IsSuccess);
        Assert.AreEqual("A \"quoted\" name 雪", result.Message!.Payload.GetProperty("username").GetString());
        Assert.IsFalse(BridgeJsonCodec.Deserialize(json, BridgeDirection.JavaScriptToNative).IsSuccess);
    }

    [TestMethod]
    public void CollaborationProfileRejectsMissingAndEmptyNames()
    {
        foreach (object payload in new object[] { new { }, new { username = " " }, new { username = 123 } })
        {
            BridgeMessage command = BridgeMessage.Create(BridgeEvents.SetCollaborationProfile, payload);
            Assert.ThrowsExactly<ArgumentException>(() => BridgeJsonCodec.Serialize(command, BridgeDirection.NativeToJavaScript));
        }
    }

    [TestMethod]
    public async Task DeserializeAcceptsVersionedFixture()
    {
        string fixturePath = Path.Combine(
            AppContext.BaseDirectory,
            "Fixtures",
            "canvas-ready.v1.json");
        string json = await File.ReadAllTextAsync(fixturePath);

        BridgeParseResult result = BridgeJsonCodec.Deserialize(
            json,
            BridgeDirection.JavaScriptToNative);

        Assert.IsTrue(result.IsSuccess, result.Error);
        BridgeMessage message = result.Message ??
            throw new AssertFailedException("The parsed bridge message was null.");
        Assert.AreEqual(BridgeEvents.CanvasReady, message.EventName);
    }

    [TestMethod]
    public void DeserializeRejectsUnsupportedProtocolVersion()
    {
        const string Json = """
            {
              "protocolVersion": 99,
              "messageId": "8dd00a0e-a525-4b97-8176-a1c3e1ab003c",
              "event": "canvas.ready",
              "payload": {}
            }
            """;

        BridgeParseResult result = BridgeJsonCodec.Deserialize(
            Json,
            BridgeDirection.JavaScriptToNative);

        Assert.IsFalse(result.IsSuccess);
        StringAssert.Contains(result.Error ?? string.Empty, "Unsupported bridge protocol version");
    }

    [TestMethod]
    public void DeserializeRejectsEventInWrongDirection()
    {
        const string Json = """
            {
              "protocolVersion": 1,
              "messageId": "8dd00a0e-a525-4b97-8176-a1c3e1ab003c",
              "event": "document.open",
              "payload": {}
            }
            """;

        BridgeParseResult result = BridgeJsonCodec.Deserialize(
            Json,
            BridgeDirection.JavaScriptToNative);

        Assert.IsFalse(result.IsSuccess);
        StringAssert.Contains(result.Error ?? string.Empty, "not allowed");
    }

    [TestMethod]
    public void DeserializeRejectsUnknownEnvelopeProperty()
    {
        const string Json = """
            {
              "protocolVersion": 1,
              "messageId": "8dd00a0e-a525-4b97-8176-a1c3e1ab003c",
              "event": "canvas.ready",
              "payload": {},
              "unexpected": true
            }
            """;

        BridgeParseResult result = BridgeJsonCodec.Deserialize(
            Json,
            BridgeDirection.JavaScriptToNative);

        Assert.IsFalse(result.IsSuccess);
    }

    [TestMethod]
    public void DeserializeRejectsInvalidEventPayload()
    {
        const string Json = """
            {
              "protocolVersion": 1,
              "messageId": "8dd00a0e-a525-4b97-8176-a1c3e1ab003c",
              "event": "document.changed",
              "payload": { "isDirty": "yes" }
            }
            """;

        BridgeParseResult result = BridgeJsonCodec.Deserialize(
            Json,
            BridgeDirection.JavaScriptToNative);

        Assert.IsFalse(result.IsSuccess);
        StringAssert.Contains(result.Error ?? string.Empty, "must be a boolean");
    }

    [TestMethod]
    public void SerializeProducesNativeToJavaScriptMessage()
    {
        BridgeMessage message = BridgeMessage.Create(
            BridgeEvents.RequestSnapshot,
            new
            {
                fileId = "document-1",
                streamId = "stream-1",
                chunkSize = 65_536,
                includeFiles = true,
            });

        string json = BridgeJsonCodec.Serialize(message, BridgeDirection.NativeToJavaScript);

        StringAssert.Contains(json, "\"protocolVersion\":1");
        StringAssert.Contains(json, "\"event\":\"document.requestSnapshot\"");
    }

    [TestMethod]
    public void DeserializeAcceptsDocumentLoadAcknowledgement()
    {
        const string Json = """
            {
              "protocolVersion": 1,
              "messageId": "8dd00a0e-a525-4b97-8176-a1c3e1ab003c",
              "correlationId": "45d222b0-a289-42eb-bbf1-abecdce57029",
              "event": "document.loaded",
              "payload": { "fileId": "document-1" }
            }
            """;

        BridgeParseResult result = BridgeJsonCodec.Deserialize(
            Json,
            BridgeDirection.JavaScriptToNative);

        Assert.IsTrue(result.IsSuccess, result.Error);
    }

    [TestMethod]
    public void DeserializeAcceptsSnapshotStreamChunk()
    {
        const string Json = """
            {
              "protocolVersion": 1,
              "messageId": "8dd00a0e-a525-4b97-8176-a1c3e1ab003c",
              "event": "document.snapshotStreamChunk",
              "payload": {
                "streamId": "stream-1",
                "index": 0,
                "base64": "e30="
              }
            }
            """;

        BridgeParseResult result = BridgeJsonCodec.Deserialize(
            Json,
            BridgeDirection.JavaScriptToNative);

        Assert.IsTrue(result.IsSuccess, result.Error);
    }

    [TestMethod]
    public void SerializeAcceptsSupportedCanvasTool()
    {
        BridgeMessage message = BridgeMessage.Create(
            BridgeEvents.SetTool,
            new { tool = "rectangle" });

        string json = BridgeJsonCodec.Serialize(message, BridgeDirection.NativeToJavaScript);

        StringAssert.Contains(json, "\"event\":\"canvas.setTool\"");
        StringAssert.Contains(json, "\"tool\":\"rectangle\"");
    }

    [TestMethod]
    public void SerializeAcceptsDocumentPreviewRequest()
    {
        BridgeMessage message = BridgeMessage.Create(
            BridgeEvents.RequestPreview,
            new
            {
                document = new
                {
                    elements = Array.Empty<object>(),
                    appState = new { },
                    files = new { },
                },
                theme = "dark",
            });

        string json = BridgeJsonCodec.Serialize(message, BridgeDirection.NativeToJavaScript);

        StringAssert.Contains(json, "\"event\":\"document.requestPreview\"");
    }

    [TestMethod]
    public void DeserializeAcceptsDocumentPreviewResponse()
    {
        const string Json = """
            {
              "protocolVersion": 1,
              "messageId": "8dd00a0e-a525-4b97-8176-a1c3e1ab003c",
              "correlationId": "45d222b0-a289-42eb-bbf1-abecdce57029",
              "event": "document.preview",
              "payload": { "blobData": "iVBORw0KGgo=" }
            }
            """;

        BridgeParseResult result = BridgeJsonCodec.Deserialize(
            Json,
            BridgeDirection.JavaScriptToNative);

        Assert.IsTrue(result.IsSuccess, result.Error);
    }

    [TestMethod]
    public void DeserializeRejectsUnsupportedCanvasTool()
    {
        const string Json = """
            {
              "protocolVersion": 1,
              "messageId": "8dd00a0e-a525-4b97-8176-a1c3e1ab003c",
              "event": "canvas.toolChanged",
              "payload": { "tool": "not-a-tool" }
            }
            """;

        BridgeParseResult result = BridgeJsonCodec.Deserialize(
            Json,
            BridgeDirection.JavaScriptToNative);

        Assert.IsFalse(result.IsSuccess);
        StringAssert.Contains(result.Error ?? string.Empty, "not supported");
    }

    [TestMethod]
    public void DeserializeAcceptsSupportedKeyboardAction()
    {
        const string Json = """
            {
              "protocolVersion": 1,
              "messageId": "8dd00a0e-a525-4b97-8176-a1c3e1ab003c",
              "event": "canvas.keyboardAction",
              "payload": { "key": "7" }
            }
            """;

        BridgeParseResult result = BridgeJsonCodec.Deserialize(
            Json,
            BridgeDirection.JavaScriptToNative);

        Assert.IsTrue(result.IsSuccess, result.Error);
    }

    [TestMethod]
    [DataRow("q")]
    [DataRow("space")]
    public void SerializeRejectsUnsupportedForwardedKeyboardAction(string key)
    {
        BridgeMessage message = BridgeMessage.Create(
            BridgeEvents.PerformKeyboardAction,
            new { key });

        Assert.Throws<ArgumentException>(() =>
            BridgeJsonCodec.Serialize(message, BridgeDirection.NativeToJavaScript));
    }
}
