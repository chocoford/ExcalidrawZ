using ExcalidrawZ.Canvas.Bridge;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Canvas.Tests;

[TestClass]
public sealed class CanvasClientTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    private static BridgeMessage Request() => BridgeMessage.Create(BridgeEvents.RequestExport, new { contextId = "scene", format = "snapshot" });
    private static BridgeMessage Reply(BridgeMessage request, string value = "result", string responseEvent = BridgeEvents.DocumentExport) =>
        BridgeMessage.Create(responseEvent, new { value }, request.MessageId);

    [TestMethod]
    public async Task RegistersRequestsBeforeSendingSoImmediateRepliesAreNotLost()
    {
        CanvasClient? client = null;
        client = new CanvasClient(message => client!.TryHandleReply(Reply(message)));
        using (client)
        {
            var result = await client.RequestAsync(Request(), BridgeEvents.DocumentExport, Timeout);
            Assert.AreEqual("result", result.GetProperty("value").GetString());
        }
    }

    [TestMethod]
    public async Task ConcurrentRequestsAcceptOnlyTheirOwnReplyEvenWhenRepliesArriveOutOfOrder()
    {
        using CanvasClient client = new(_ => { });
        BridgeMessage first = Request();
        BridgeMessage second = Request();
        var firstResult = client.RequestAsync(first, BridgeEvents.DocumentExport, Timeout);
        var secondResult = client.RequestAsync(second, BridgeEvents.DocumentExport, Timeout);
        Assert.IsTrue(client.TryHandleReply(Reply(second, "second")));
        Assert.AreEqual("second", (await secondResult).GetProperty("value").GetString());
        Assert.IsFalse(firstResult.IsCompleted);
        Assert.IsTrue(client.TryHandleReply(Reply(first, "first")));
        Assert.AreEqual("first", (await firstResult).GetProperty("value").GetString());
    }

    [TestMethod]
    public async Task UnsolicitedAndWrongResponseEventsStayWithTheirOriginalOwner()
    {
        using CanvasClient client = new(_ => { });
        BridgeMessage request = Request();
        var result = client.RequestAsync(request, BridgeEvents.DocumentExport, Timeout);
        Assert.IsFalse(client.TryHandleReply(BridgeMessage.Create(BridgeEvents.CanvasReady, new { })));
        Assert.IsFalse(client.TryHandleReply(Reply(Request())));
        Assert.IsFalse(client.TryHandleReply(Reply(request, responseEvent: BridgeEvents.DocumentPreview)));
        Assert.IsFalse(result.IsCompleted);
        client.TryHandleReply(Reply(request));
        await result;
    }

    [TestMethod]
    public async Task BridgeErrorsFailOnlyTheMatchingRequest()
    {
        using CanvasClient client = new(_ => { });
        BridgeMessage failed = Request();
        BridgeMessage successful = Request();
        var failure = client.RequestAsync(failed, BridgeEvents.DocumentExport, Timeout);
        var success = client.RequestAsync(successful, BridgeEvents.DocumentExport, Timeout);
        client.TryHandleReply(BridgeMessage.Create(BridgeEvents.BridgeError, new { message = "render failed" }, failed.MessageId));
        var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => failure);
        Assert.AreEqual("render failed", error.Message);
        Assert.IsFalse(success.IsCompleted);
        client.TryHandleReply(Reply(successful));
        await success;
    }

    [TestMethod]
    public async Task AlreadyCanceledRequestsAreNeverSent()
    {
        int sends = 0;
        using CanvasClient client = new(_ => sends++);
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            client.RequestAsync(Request(), BridgeEvents.DocumentExport, Timeout, cancellation.Token));
        Assert.AreEqual(0, sends);
    }

    [TestMethod]
    public async Task CancellationUnregistersTheRequestAndRejectsItsLateReply()
    {
        using CanvasClient client = new(_ => { });
        using CancellationTokenSource cancellation = new();
        BridgeMessage request = Request();
        var result = client.RequestAsync(request, BridgeEvents.DocumentExport, Timeout, cancellation.Token);
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => result);
        Assert.IsFalse(client.TryHandleReply(Reply(request)));
    }

    [TestMethod]
    public async Task TimeoutUnregistersTheRequestAndRejectsItsLateReply()
    {
        using CanvasClient client = new(_ => { });
        BridgeMessage request = Request();
        await Assert.ThrowsExactlyAsync<TimeoutException>(() =>
            client.RequestAsync(request, BridgeEvents.DocumentExport, TimeSpan.Zero));
        Assert.IsFalse(client.TryHandleReply(Reply(request)));
    }

    [TestMethod]
    public async Task ATransportFailureDoesNotLeaveAnOrphanedRequest()
    {
        using CanvasClient client = new(_ => throw new IOException("host closed"));
        BridgeMessage request = Request();
        await Assert.ThrowsExactlyAsync<IOException>(() => client.RequestAsync(request, BridgeEvents.DocumentExport, Timeout));
        Assert.IsFalse(client.TryHandleReply(Reply(request)));
    }

    [TestMethod]
    public async Task DisposalCancelsPendingWorkAndPreventsFurtherSends()
    {
        int sends = 0;
        CanvasClient client = new(_ => sends++);
        BridgeMessage request = Request();
        var result = client.RequestAsync(request, BridgeEvents.DocumentExport, Timeout);
        client.Dispose();
        await Assert.ThrowsAsync<OperationCanceledException>(() => result);
        Assert.IsFalse(client.TryHandleReply(Reply(request)));
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => client.RequestAsync(Request(), BridgeEvents.DocumentExport, Timeout));
        Assert.AreEqual(1, sends);
    }

    [TestMethod]
    public async Task SeparateHostsNeverCompleteEachOthersRequests()
    {
        using CanvasClient main = new(_ => { });
        using CanvasClient preview = new(_ => { });
        BridgeMessage sameId = Request();
        var mainResult = main.RequestAsync(sameId, BridgeEvents.DocumentExport, Timeout);
        var previewResult = preview.RequestAsync(sameId, BridgeEvents.DocumentExport, Timeout);
        main.TryHandleReply(Reply(sameId, "main"));
        Assert.AreEqual("main", (await mainResult).GetProperty("value").GetString());
        Assert.IsFalse(previewResult.IsCompleted);
        preview.TryHandleReply(Reply(sameId, "preview"));
        Assert.AreEqual("preview", (await previewResult).GetProperty("value").GetString());
    }

    [TestMethod]
    public async Task RejectedPreviewMessagesCanFailAllItsPendingConversionsWithoutDisposingTheClient()
    {
        using CanvasClient client = new(_ => { });
        var first = client.RequestAsync(Request(), BridgeEvents.DocumentExport, Timeout);
        var second = client.RequestAsync(Request(), BridgeEvents.DocumentExport, Timeout);
        client.FailPending(new InvalidOperationException("invalid response"));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => first);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => second);

        BridgeMessage next = Request();
        var result = client.RequestAsync(next, BridgeEvents.DocumentExport, Timeout);
        client.TryHandleReply(Reply(next));
        await result;
    }
}
