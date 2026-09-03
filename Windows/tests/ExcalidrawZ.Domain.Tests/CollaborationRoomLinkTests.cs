using ExcalidrawZ.Domain.Collaboration;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Domain.Tests;

[TestClass]
public sealed class CollaborationRoomLinkTests
{
    [TestMethod]
    public void CreateProducesAValidExcalidrawRoom()
    {
        CollaborationRoomLink room = CollaborationRoomLink.Create("Planning");

        Assert.IsTrue(CollaborationRoomLink.IsValidRoomId(room.RoomId));
        Assert.AreEqual("Planning", room.SuggestedName);
        Assert.IsTrue(room.InvitationUrl.Contains("#room=", StringComparison.Ordinal));
    }

    [TestMethod]
    public void TryParseAcceptsAnExcalidrawInvitation()
    {
        const string roomId = "12345678901234567890,1234567890123456789012";

        bool parsed = CollaborationRoomLink.TryParse(
            $"https://excalidraw.com/?name=Design%20Room#room={roomId}",
            out CollaborationRoomLink? room);

        Assert.IsTrue(parsed);
        Assert.AreEqual(roomId, room?.RoomId);
        Assert.AreEqual("Design Room", room?.SuggestedName);
    }

    [TestMethod]
    public void TryParseRejectsMalformedRoomIds()
    {
        Assert.IsFalse(CollaborationRoomLink.TryParse("short,key", out _));
        Assert.IsFalse(CollaborationRoomLink.TryParse("https://example.com/#room=x,y", out _));
    }

    [TestMethod]
    public void TryParseAcceptsTheMacCustomSchemeEncoding()
    {
        const string roomId = "12345678901234567890,1234567890123456789012";
        string encoded = string.Concat(System.Text.Encoding.UTF8
            .GetBytes(roomId)
            .Select(value => ((byte)(value ^ 0xAA)).ToString(
                "x2",
                System.Globalization.CultureInfo.InvariantCulture)));

        bool parsed = CollaborationRoomLink.TryParse(
            $"excalidrawz://collab/{encoded}?name=Planning",
            out CollaborationRoomLink? room);

        Assert.IsTrue(parsed);
        Assert.AreEqual(roomId, room?.RoomId);
        Assert.AreEqual("Planning", room?.SuggestedName);
    }
}
