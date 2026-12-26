using ExcalidrawZ.Canvas.Bridge;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Canvas.Tests;

[TestClass]
public sealed class BridgeJsonCodecTests
{
    [TestMethod]
    public void AiNavigationCommandsAndRepliesHaveRegisteredDirectionalSchemas()
    {
        var request = BridgeMessage.Create(BridgeEvents.NavigateCanvas, new { contextId = "drawing", arguments = new { action = "get_camera" } });
        string json = BridgeJsonCodec.Serialize(request, BridgeDirection.NativeToJavaScript);
        Assert.IsTrue(BridgeJsonCodec.Deserialize(json, BridgeDirection.NativeToJavaScript).IsSuccess);
        Assert.IsFalse(BridgeJsonCodec.Deserialize(json, BridgeDirection.JavaScriptToNative).IsSuccess);
        Assert.ThrowsExactly<ArgumentException>(() => BridgeJsonCodec.Serialize(BridgeMessage.Create(BridgeEvents.NavigateCanvas,
            new { contextId = "drawing", arguments = new { zoom = 2 } }), BridgeDirection.NativeToJavaScript));
        var reply = BridgeMessage.Create(BridgeEvents.CanvasNavigated, new { ok = true, action = "get_camera", camera = new { scrollX = 0, scrollY = 0, zoom = 1 } }, request.MessageId);
        Assert.IsTrue(BridgeJsonCodec.Deserialize(BridgeJsonCodec.Serialize(reply, BridgeDirection.JavaScriptToNative), BridgeDirection.JavaScriptToNative).IsSuccess);
    }

    [TestMethod]
    public void NativeDropValidatesBothBridgeDirectionsAndRejectsUnboundedReads()
    {
        Guid id = Guid.NewGuid();
        var started = BridgeMessage.Create(BridgeEvents.NativeDropStarted, new { id, contextId = "drawing", fileName = "A.excalidraw", size = 3 });
        string message = BridgeJsonCodec.Serialize(started, BridgeDirection.JavaScriptToNative);
        Assert.IsTrue(BridgeJsonCodec.Deserialize(message, BridgeDirection.JavaScriptToNative).IsSuccess);
        Assert.IsFalse(BridgeJsonCodec.Deserialize(message, BridgeDirection.NativeToJavaScript).IsSuccess);
        var read = BridgeMessage.Create(BridgeEvents.ReadNativeDrop, new { id, offset = 0, length = 3 });
        _ = BridgeJsonCodec.Serialize(read, BridgeDirection.NativeToJavaScript);
        _ = BridgeJsonCodec.Serialize(BridgeMessage.Create(BridgeEvents.NativeDropChunk, new { id, offset = 0, base64 = "YWJj" }, read.MessageId), BridgeDirection.JavaScriptToNative);
        _ = BridgeJsonCodec.Serialize(BridgeMessage.Create(BridgeEvents.ReleaseNativeDrop, new { id }), BridgeDirection.NativeToJavaScript);
        Assert.ThrowsExactly<ArgumentException>(() => BridgeJsonCodec.Serialize(
            BridgeMessage.Create(BridgeEvents.ReadNativeDrop, new { id, offset = 0, length = 131073 }), BridgeDirection.NativeToJavaScript));
    }

    [TestMethod]
    public void ViewerFramesHaveAnExplicitSessionContextAndDirection()
    {
        var payload = new { sessionId = "viewer-session", contextId = "drawing-a",
            viewport = new { scrollX = 20, scrollY = -30, zoom = 2, width = 800, height = 600 },
            pointer = new { visible = true, x = 120.5, y = -40.0, pressed = true, laser = false } };
        string json = BridgeJsonCodec.Serialize(BridgeMessage.Create(BridgeEvents.ViewerStateChanged, payload), BridgeDirection.JavaScriptToNative);
        Assert.IsTrue(BridgeJsonCodec.Deserialize(json, BridgeDirection.JavaScriptToNative).IsSuccess);
        Assert.IsFalse(BridgeJsonCodec.Deserialize(json, BridgeDirection.NativeToJavaScript).IsSuccess);
        string update = BridgeJsonCodec.Serialize(BridgeMessage.Create(BridgeEvents.UpdateViewerPointer, payload), BridgeDirection.NativeToJavaScript);
        Assert.IsTrue(BridgeJsonCodec.Deserialize(update, BridgeDirection.NativeToJavaScript).IsSuccess);
        Assert.IsFalse(BridgeJsonCodec.Deserialize(update, BridgeDirection.JavaScriptToNative).IsSuccess);
    }

    [TestMethod]
    public void ViewerRejectsMissingContextAndMalformedPointerPayloads()
    {
        foreach (object payload in new object[] {
            new { sessionId = "s", viewport = new { }, pointer = new { visible = true } },
            new { sessionId = "s", contextId = "f", viewport = new { }, pointer = new[] { 1 } },
            new { sessionId = "s", contextId = "f", viewport = 1, pointer = new { } } })
            Assert.ThrowsExactly<ArgumentException>(() => BridgeJsonCodec.Serialize(
                BridgeMessage.Create(BridgeEvents.ViewerStateChanged, payload), BridgeDirection.JavaScriptToNative));
    }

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
    public void SerializeAcceptsLiveViewportPreviewByContext()
    {
        var message = BridgeMessage.Create(BridgeEvents.RequestPreview,
            new { contextId = "drawing-a", theme = "dark", maxViewportEdge = 720 });
        string json = BridgeJsonCodec.Serialize(message, BridgeDirection.NativeToJavaScript);
        StringAssert.Contains(json, "\"contextId\":\"drawing-a\"");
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
