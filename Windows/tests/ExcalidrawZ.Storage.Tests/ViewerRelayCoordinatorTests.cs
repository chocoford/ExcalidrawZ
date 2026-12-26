using ExcalidrawZ.Storage.Viewer;
using Microsoft.VisualStudio.TestTools.UnitTesting;
namespace ExcalidrawZ.Storage.Tests;
[TestClass]
public sealed class ViewerRelayCoordinatorTests
{
    private sealed class Peer : IViewerPeer { internal readonly List<ViewerMessage> Messages = []; public bool Send(ViewerMessage message) { Messages.Add(message); return true; } }
    [TestMethod]
    public void ViewerFollowsFocusAndSurvivesItsOriginalEditorClosing()
    {
        ViewerRelayCoordinator coordinator = new(); Peer a = new(), b = new(); List<ViewerMessage> audience = []; coordinator.Audience += audience.Add;
        void Register(Peer peer, string context, long focused)
        {
            coordinator.Receive(peer, ViewerMessage.Create("hello", new { focusedAt = focused }));
            coordinator.Receive(peer, ViewerMessage.Create("availability", new { hasDrawing = true, ready = true, contextId = context }));
        }
        Register(a, "a", 1); Register(b, "b", 2); Assert.IsFalse(b.Messages.Any(message => message.Kind == "start"));
        coordinator.SetAudienceReady(true); Assert.AreEqual("b", b.Messages.Last().Payload.GetProperty("contextId").GetString());
        coordinator.Receive(a, ViewerMessage.Create("focus", new { focusedAt = 3L })); Assert.AreEqual("start", a.Messages.Last().Kind); Assert.AreEqual("stop", b.Messages.Last().Kind);
        int before = audience.Count;
        coordinator.Receive(b, ViewerMessage.Create("scene", new { sessionId = coordinator.SessionId, contextId = "b" })); Assert.HasCount(before, audience);
        coordinator.Disconnect(a); Assert.AreEqual("start", b.Messages.Last().Kind);
        coordinator.Receive(b, ViewerMessage.Create("availability", new { hasDrawing = false, ready = false, contextId = (string?)null }));
        Assert.AreEqual("waiting", audience.Last().Payload.GetProperty("state").GetString());
        coordinator.Disconnect(b); Assert.AreEqual("waiting", audience.Last().Payload.GetProperty("state").GetString());
    }
    [TestMethod]
    public void ViewerNeverStreamsALockedDrawingWhileReadinessIsStale()
    {
        ViewerRelayCoordinator coordinator = new();
        Peer peer = new();
        List<ViewerMessage> audience = [];
        coordinator.Audience += audience.Add;
        coordinator.Receive(peer, ViewerMessage.Create("hello", new { focusedAt = 1L }));
        coordinator.SetAudienceReady(true);
        coordinator.Receive(peer, ViewerMessage.Create("availability", new { hasDrawing = true, ready = true, contextId = "drawing" }));
        coordinator.Receive(peer, ViewerMessage.Create("availability", new { hasDrawing = true, ready = true, contextId = "drawing", locked = true }));
        int messages = audience.Count;

        coordinator.Receive(peer, ViewerMessage.Create("scene", new { sessionId = coordinator.SessionId, contextId = "drawing", sequence = 1 }));

        Assert.AreEqual("stop", peer.Messages.Last().Kind);
        Assert.AreEqual("locked", audience.Last().Payload.GetProperty("state").GetString());
        Assert.IsNull(audience.Last().Payload.GetProperty("contextId").GetString());
        Assert.HasCount(messages, audience);
    }

    [TestMethod]
    public void ViewerRejectsOldContextsAndAcknowledgesOnlyCurrentSource()
    {
        ViewerRelayCoordinator coordinator = new(); Peer peer = new(); int frames = 0;
        coordinator.Audience += message => { if (message.Kind == "scene") frames++; };
        coordinator.Receive(peer, ViewerMessage.Create("hello", new { focusedAt = 1L })); coordinator.SetAudienceReady(true);
        coordinator.Receive(peer, ViewerMessage.Create("availability", new { hasDrawing = true, ready = true, contextId = "new" }));
        coordinator.Receive(peer, ViewerMessage.Create("scene", new { sessionId = coordinator.SessionId, contextId = "old" })); Assert.AreEqual(0, frames);
        var current = ViewerMessage.Create("scene", new { sessionId = coordinator.SessionId, contextId = "new", sequence = 8 });
        coordinator.Receive(peer, current); coordinator.Acknowledge(current.Payload); Assert.AreEqual(1, frames); Assert.AreEqual("ack", peer.Messages.Last().Kind);
        coordinator.SetAudienceReady(false); coordinator.Receive(peer, current); Assert.AreEqual(1, frames);
        coordinator.SetAudienceReady(true); Assert.AreEqual("start", peer.Messages.Last().Kind);
        string? availability = null; coordinator.Audience += message => { if (message.Kind == "availability") availability = message.Payload.GetProperty("state").GetString(); };
        coordinator.Receive(peer, ViewerMessage.Create("availability", new { hasDrawing = true, ready = false, contextId = (string?)null, locked = true }));
        Assert.AreEqual("locked", availability);
    }
}
