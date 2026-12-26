using ExcalidrawZ.Canvas.Hosting;

namespace ExcalidrawZ.Canvas.Tests;

[TestClass]
public sealed class CanvasDocumentNavigationTests
{
    private static readonly Uri Origin = new("http://127.0.0.1:8486/index.html");
    private const string RoomId = "abcdefghijklmnopqrst,abcdefghijklmnopqrstuv";

    [TestMethod]
    public void EnteringARoomChangesTheDocumentUrlBeyondItsFragment()
    {
        CanvasDocumentNavigation editor = new(Origin);
        CanvasDocumentNavigation room = new(Origin, RoomId);
        Assert.AreNotEqual(editor.DocumentUri.GetLeftPart(UriPartial.Query), room.DocumentUri.GetLeftPart(UriPartial.Query));
        Assert.AreEqual("#room=" + RoomId, Uri.UnescapeDataString(room.DocumentUri.Fragment));
        Assert.AreEqual(Origin.Authority, room.DocumentUri.Authority);
        Assert.AreEqual("/index.html", room.DocumentUri.AbsolutePath);
    }

    [TestMethod]
    public void NewRoomDocumentsAndReconnectsHaveIndependentBootstrapIdentities()
    {
        CanvasDocumentNavigation first = new(Origin, RoomId);
        CanvasDocumentNavigation reentered = new(Origin, RoomId);
        CanvasDocumentNavigation another = new(Origin, "another-room,key");
        Assert.IsFalse(reentered.MatchesSource(first.DocumentUri.AbsoluteUri));
        Assert.IsFalse(another.MatchesSource(reentered.DocumentUri.AbsoluteUri));
        Assert.IsTrue(reentered.MatchesSource(reentered.DocumentUri.AbsoluteUri));
    }

    [TestMethod]
    public void OldPageReadyAndNavigationCompletionCannotCompleteTheNewRoomLoad()
    {
        CanvasDocumentNavigation old = new(Origin);
        CanvasDocumentNavigation room = new(Origin, RoomId);
        Assert.IsFalse(room.TryStart(old.DocumentUri.AbsoluteUri, 1));
        Assert.IsFalse(room.IsCurrent(1));
        Assert.IsTrue(room.TryStart(room.DocumentUri.AbsoluteUri, 2));
        Assert.IsFalse(room.IsCurrent(1));
        Assert.IsTrue(room.IsCurrent(2));
        Assert.IsFalse(room.MatchesSource(old.DocumentUri.AbsoluteUri));
        Assert.IsFalse(room.MatchesSource("https://excalidraw.com/"));
        Assert.IsFalse(room.MatchesSource("not a URL"));
    }

    [TestMethod]
    public void UpdatingTheRoomHashDoesNotInvalidateTheCurrentDocumentsBridge()
    {
        CanvasDocumentNavigation room = new(Origin, RoomId);
        Assert.IsTrue(room.MatchesSource(room.DocumentUri.GetLeftPart(UriPartial.Query)));
        Assert.IsTrue(room.MatchesSource(room.DocumentUri.GetLeftPart(UriPartial.Query) + "#room=updated,key"));
    }

    [TestMethod]
    public void CloudRoomsPreserveTheConfiguredRootOrSubpathAndItsQuery()
    {
        CanvasDocumentNavigation root = new(new Uri("https://collaboration.example.test/"), RoomId);
        CanvasDocumentNavigation embedded = new(new Uri("https://collaboration.example.test/editor/?native=1"), RoomId);
        Assert.AreEqual("/", root.DocumentUri.AbsolutePath);
        Assert.AreEqual("/editor/", embedded.DocumentUri.AbsolutePath);
        StringAssert.Contains(embedded.DocumentUri.Query, "native=1&canvasSession=");
        Assert.AreEqual("#room=" + RoomId, Uri.UnescapeDataString(embedded.DocumentUri.Fragment));
    }

    [TestMethod]
    public void SwitchingBetweenCloudAndLocalChangesTheOnlyTrustedPageOrigin()
    {
        CanvasDocumentNavigation cloud = new(new Uri("https://collaboration.example.test/"), RoomId);
        CanvasDocumentNavigation local = new(Origin);
        Assert.IsTrue(cloud.IsTrustedOrigin(cloud.DocumentUri.AbsoluteUri));
        Assert.IsFalse(cloud.IsTrustedOrigin(local.DocumentUri.AbsoluteUri));
        Assert.IsFalse(cloud.IsTrustedOrigin("https://collaboration.example.test.attacker.test/"));
        Assert.IsFalse(cloud.IsTrustedOrigin("http://collaboration.example.test/"));
        Assert.IsTrue(local.IsTrustedOrigin(local.DocumentUri.AbsoluteUri));
        Assert.IsFalse(local.IsTrustedOrigin(cloud.DocumentUri.AbsoluteUri));
        Assert.IsFalse(local.MatchesSource(cloud.DocumentUri.AbsoluteUri));
    }
}
