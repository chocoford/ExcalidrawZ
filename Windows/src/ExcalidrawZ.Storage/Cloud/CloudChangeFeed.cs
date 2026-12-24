namespace ExcalidrawZ.Storage.Cloud;

internal sealed record CloudIndexedItem(string Key, string Parent, CloudItem Item);
internal sealed record CloudIndexChange(string Key, CloudIndexedItem? Entry);
internal sealed record CloudChangePage(IReadOnlyList<CloudIndexChange> Changes, string Cursor, bool HasMore);

internal interface ICloudChangeFeed
{
    Task<string> ResolveRootKeyAsync(string rootId, CancellationToken token);
    Task<CloudChangePage> ReadChangesAsync(string rootId, string? cursor, CancellationToken token);
}

internal sealed class CloudChangeCursorExpiredException() : IOException("The cloud change cursor needs to be rebuilt.");
internal sealed class CloudChangeFeedUnavailableException() : IOException("The cloud provider cannot list changes for this folder.");
