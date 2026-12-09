namespace ExcalidrawZ.Domain.Subscriptions;

public enum SubscriptionPlan
{
    Free,
    Starter,
    Pro,
    Max,
    Max10x,
}

/// <summary>Feature policy matching the Apple client, independent of a platform's purchase provider.</summary>
public sealed record SubscriptionEntitlements(SubscriptionPlan Plan, bool HasLegacyMembership = false)
{
    public static SubscriptionEntitlements Free { get; } = new(SubscriptionPlan.Free);

    private bool HasPaidPlan => Plan is SubscriptionPlan.Starter or SubscriptionPlan.Pro or
        SubscriptionPlan.Max or SubscriptionPlan.Max10x;

    public int? CollaborationRoomLimit => HasPaidPlan || HasLegacyMembership ? null : 1;
    public bool CanUsePresentation => HasPaidPlan;
    public bool CanUseOptimizedMcpServices => HasPaidPlan;
    public bool CanUseOptimizedByokServices => HasPaidPlan;
    public bool CanUseExtraHighAiModel => Plan is SubscriptionPlan.Max or SubscriptionPlan.Max10x;

    public bool CanSaveCollaborationRoom(IEnumerable<string> savedRoomIds, string? roomId = null) =>
        IsWithinRoomLimit(savedRoomIds, roomId);

    public bool CanConnectCollaborationRoom(IEnumerable<string> connectedRoomIds, string roomId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(roomId);
        return IsWithinRoomLimit(connectedRoomIds, roomId);
    }

    private bool IsWithinRoomLimit(IEnumerable<string> roomIds, string? roomId)
    {
        ArgumentNullException.ThrowIfNull(roomIds);
        if (CollaborationRoomLimit is not { } limit) return true;
        HashSet<string> rooms = new(roomIds, StringComparer.Ordinal);
        // Reopening a retained connection or rejoining a known room consumes no additional slot.
        return roomId is not null && rooms.Contains(roomId) || rooms.Count < limit;
    }
}
