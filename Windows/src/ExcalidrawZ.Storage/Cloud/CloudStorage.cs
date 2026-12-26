using System.Net;
using System.Text.Json;
using ExcalidrawZ.Domain.Documents;

namespace ExcalidrawZ.Storage.Cloud;

public sealed record CloudItem(string Id, string Name, bool IsFolder, string? Version, long Size = 0, DateTime? ModifiedAtUtc = null);
public sealed record CloudConnection(string Id, string Provider, string DisplayName, string RootId, string? ServerUrl = null,
    string? Username = null, string? ProviderAccountId = null)
{
    public string GetLocationName(string providerName)
    {
        if (RootId == "root" || Provider == "webdav" && RootId == ServerUrl || string.IsNullOrWhiteSpace(DisplayName))
            return providerName;
        // Existing connections store "provider · folder". Remove only the prefix this provider added.
        string prefix = providerName + " · ";
        string folderName = DisplayName.StartsWith(prefix, StringComparison.Ordinal) ? DisplayName[prefix.Length..] : DisplayName;
        return folderName == "root" || string.IsNullOrWhiteSpace(folderName) ? providerName : folderName;
    }
}
public sealed record CloudTokens(string AccessToken, string? RefreshToken, DateTimeOffset ExpiresAt,
    string? ProviderAccountId = null)
{
    public CloudTokens? AcceptReconnect(CloudTokens candidate) =>
        !string.IsNullOrWhiteSpace(ProviderAccountId) &&
        string.Equals(ProviderAccountId, candidate.ProviderAccountId, StringComparison.Ordinal)
            ? candidate with { RefreshToken = candidate.RefreshToken ?? RefreshToken }
            : null;
}
public sealed class CloudConflictException() : IOException("The cloud drawing changed. Refresh before saving to keep both versions.");
public sealed class CloudRateLimitedException(DateTimeOffset? retryAt) : IOException("The cloud provider is receiving too many requests. Try again later.")
{
    public DateTimeOffset? RetryAt { get; } = retryAt;
}

public interface ICloudStorageProvider
{
    bool HasStableItemIds => true;
    string RelocateDescendantId(string itemId, string originalFolderId, string renamedFolderId) => itemId;

    Task<IReadOnlyList<CloudItem>> ListAsync(string folderId, CancellationToken token = default);
    async Task<CloudItem?> FindDrawingAsync(string folderId, CloudItem drawing, CancellationToken token = default) =>
        (await ListAsync(folderId, token).ConfigureAwait(false)).FirstOrDefault(item => !item.IsFolder && item.Id == drawing.Id && item.Name == drawing.Name);
    Task<byte[]> DownloadAsync(CloudItem item, CancellationToken token = default);
    Task<CloudItem> UploadAsync(string folderId, string name, byte[] bytes, CloudItem? existing = null, CancellationToken token = default);
    Task<CloudItem> CreateFolderAsync(string folderId, string name, CancellationToken token = default);
    Task DeleteAsync(CloudItem item, CancellationToken token = default);
    Task<CloudItem> MoveAsync(CloudItem item, string folderId, string name, CancellationToken token = default);

    /// <summary>Confirms removal of an indexed item missing from a complete remote listing.</summary>
    Task<bool> ConfirmMissingItemRemovedAsync(CloudItem item, CancellationToken token = default) =>
        Task.FromResult(true);
}

public sealed class CloudConnectionStore(string path, IAtomicDocumentStore writer)
{
    public async Task<IReadOnlyList<CloudConnection>> LoadAsync(CancellationToken token = default)
    {
        if (!File.Exists(path)) return [];
        var entries = JsonSerializer.Deserialize<CloudConnection[]>(await File.ReadAllTextAsync(path, token)) ?? [];
        if (entries.Any(entry => !Guid.TryParseExact(entry.Id, "N", out _) || entry.Provider is not ("onedrive" or "dropbox" or "webdav" or "googledrive") ||
            entry.Provider == "googledrive" && (!GoogleDriveProvider.IsItemId(entry.RootId) || string.IsNullOrWhiteSpace(entry.ProviderAccountId))))
            throw new InvalidDataException("The cloud connection catalog is damaged.");
        return entries;
    }
    public Task SaveAsync(IEnumerable<CloudConnection> entries, CancellationToken token = default) =>
        writer.WriteAsync(path, JsonSerializer.SerializeToUtf8Bytes(entries), token);
}

internal static class CloudResponse
{
    internal static DateTime? ModifiedAtUtc(JsonElement item, string field) =>
        item.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String && value.TryGetDateTimeOffset(out var date)
            ? date.UtcDateTime : null;

    internal static string ReadAccountId(JsonElement response, string propertyName) =>
        response.TryGetProperty(propertyName, out JsonElement value) &&
        value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString())
            ? value.GetString()!
            : throw new InvalidDataException("The cloud service did not return an account identifier.");

    internal static Task<byte[]> DownloadAsync(TimeSpan timeout, Func<CancellationToken, Task<byte[]>> transfer, CancellationToken token) =>
        WithDeadlineAsync(timeout, "The cloud drawing download timed out. Try again.", transfer, token);

    internal static async Task<T> WithDeadlineAsync<T>(TimeSpan timeout, string message,
        Func<CancellationToken, Task<T>> transfer, CancellationToken token)
    {
        if (timeout == Timeout.InfiniteTimeSpan) timeout = TimeSpan.FromSeconds(60);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(timeout);
        try { return await transfer(deadline.Token).ConfigureAwait(false); }
        catch (OperationCanceledException exception) when (!token.IsCancellationRequested && deadline.IsCancellationRequested)
        {
            throw new TimeoutException(message, exception);
        }
    }

    public static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken token)
    {
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            var retry = response.Headers.RetryAfter;
            throw new CloudRateLimitedException(retry?.Date ?? (retry?.Delta is { } delay ? DateTimeOffset.UtcNow + delay : null));
        }
        if (response.StatusCode is HttpStatusCode.PreconditionFailed or HttpStatusCode.Conflict) throw new CloudConflictException();
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new UnauthorizedAccessException("The cloud connection needs authorization or does not permit this operation.");
        if (!response.IsSuccessStatusCode) throw new IOException($"The cloud service returned {(int)response.StatusCode}.");
        await Task.CompletedTask;
        token.ThrowIfCancellationRequested();
    }
    public static string Segment(string value) => Uri.EscapeDataString(value);
    public static string Name(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value is "." or ".." || value.IndexOfAny(['/', '\\', '\0']) >= 0)
            throw new ArgumentException("Choose a file name without path separators.", nameof(value));
        return value;
    }
}
