using ExcalidrawZ.Domain.Subscriptions;

namespace ExcalidrawZ.Domain.Tests;

[TestClass]
public sealed class SubscriptionEntitlementsTests
{
    [TestMethod]
    public void FreeAllowsOneSavedRoomAndOneConnection()
    {
        SubscriptionEntitlements access = SubscriptionEntitlements.Free;
        Assert.AreEqual(1, access.CollaborationRoomLimit);
        Assert.IsTrue(access.CanSaveCollaborationRoom([]));
        Assert.IsFalse(access.CanSaveCollaborationRoom(["room-a"]));
        Assert.IsTrue(access.CanConnectCollaborationRoom([], "room-a"));
        Assert.IsFalse(access.CanConnectCollaborationRoom(["room-a"], "room-b"));
    }

    [TestMethod]
    public void RetainedRoomReentryAndRejoiningKnownRoomsDoNotConsumeAnotherSlot()
    {
        SubscriptionEntitlements access = SubscriptionEntitlements.Free;
        Assert.IsTrue(access.CanConnectCollaborationRoom(["room-a"], "room-a"));
        Assert.IsTrue(access.CanSaveCollaborationRoom(["room-a"], "room-a"));
        Assert.IsFalse(access.CanSaveCollaborationRoom(["room-a"], "room-b"));
    }

    [TestMethod]
    public void DisconnectFreesOnlyTheConnectionSlotWhileRemovalFreesTheSavedRoomSlot()
    {
        SubscriptionEntitlements access = SubscriptionEntitlements.Free;
        List<string> saved = ["room-a"];
        List<string> connected = ["room-a"];
        connected.Clear();
        Assert.IsTrue(access.CanConnectCollaborationRoom(connected, "room-b"));
        Assert.IsFalse(access.CanSaveCollaborationRoom(saved));
        saved.Clear();
        Assert.IsTrue(access.CanSaveCollaborationRoom(saved));
    }

    [TestMethod]
    public void ExistingRoomsAboveTheFreeLimitRemainAccessibleOneConnectionAtATime()
    {
        SubscriptionEntitlements access = SubscriptionEntitlements.Free;
        string[] restored = ["room-a", "room-b", "room-c"];
        string[] original = restored.ToArray();
        Assert.IsFalse(access.CanSaveCollaborationRoom(restored));
        Assert.IsTrue(access.CanSaveCollaborationRoom(restored, "room-b"));
        Assert.IsTrue(access.CanConnectCollaborationRoom([], "room-b"));
        Assert.IsFalse(access.CanConnectCollaborationRoom(["room-b"], "room-c"));
        Assert.IsTrue(access.CanConnectCollaborationRoom(["room-b"], "room-b"));
        CollectionAssert.AreEqual(original, restored);
    }

    [TestMethod]
    [DataRow(SubscriptionPlan.Starter)]
    [DataRow(SubscriptionPlan.Pro)]
    [DataRow(SubscriptionPlan.Max)]
    [DataRow(SubscriptionPlan.Max10x)]
    public void PaidPlansUnlockRoomsPresentationAndOptimizedMcp(SubscriptionPlan plan)
    {
        SubscriptionEntitlements access = new(plan);
        string[] rooms = Enumerable.Range(0, 50).Select(index => $"room-{index}").ToArray();
        Assert.IsNull(access.CollaborationRoomLimit);
        Assert.IsTrue(access.CanSaveCollaborationRoom(rooms));
        Assert.IsTrue(access.CanConnectCollaborationRoom(rooms, "another-room"));
        Assert.IsTrue(access.CanUsePresentation);
        Assert.IsTrue(access.CanUseOptimizedMcpServices);
    }

    [TestMethod]
    public void LegacyMembershipOnlyUnlocksTheRoomLimit()
    {
        SubscriptionEntitlements access = new(SubscriptionPlan.Free, HasLegacyMembership: true);
        Assert.IsNull(access.CollaborationRoomLimit);
        Assert.IsTrue(access.CanConnectCollaborationRoom(["room-a"], "room-b"));
        Assert.IsFalse(access.CanUsePresentation);
        Assert.IsFalse(access.CanUseOptimizedMcpServices);
        Assert.IsFalse(access.CanUseExtraHighAiModel);
    }

    [TestMethod]
    [DataRow(SubscriptionPlan.Free, false)]
    [DataRow(SubscriptionPlan.Starter, false)]
    [DataRow(SubscriptionPlan.Pro, false)]
    [DataRow(SubscriptionPlan.Max, true)]
    [DataRow(SubscriptionPlan.Max10x, true)]
    public void ExtraHighAiRequiresMax(SubscriptionPlan plan, bool expected)
    {
        Assert.AreEqual(expected, new SubscriptionEntitlements(plan).CanUseExtraHighAiModel);
    }

    [TestMethod]
    public void MissingOrUnknownPlanDoesNotUnlockPaidFeatures()
    {
        foreach (SubscriptionPlan plan in new[] { SubscriptionPlan.Free, (SubscriptionPlan)999 })
        {
            SubscriptionEntitlements access = new(plan);
            Assert.AreEqual(1, access.CollaborationRoomLimit);
            Assert.IsFalse(access.CanUsePresentation);
            Assert.IsFalse(access.CanUseOptimizedMcpServices);
            Assert.IsFalse(access.CanUseExtraHighAiModel);
        }
    }
}
