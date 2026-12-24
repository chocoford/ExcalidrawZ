using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace ExcalidrawZ.Storage.Cloud;

public sealed record GoogleDriveAccount(string Id, string? Email);

/// <summary>Drive v3 for folders and items explicitly opened with Google Picker.</summary>
public sealed class GoogleDriveProvider(HttpClient client, Func<CancellationToken, Task<string>> accessToken) : ICloudStorageProvider
{
    public const string Scope = "https://www.googleapis.com/auth/drive.file";
    public const string FolderMimeType = "application/vnd.google-apps.folder";
    private const string FilesUrl = "https://www.googleapis.com/drive/v3/files";
    private const string UploadUrl = "https://www.googleapis.com/upload/drive/v3/files";
    private const string Fields = "id,name,mimeType,version,headRevisionId,sha256Checksum,md5Checksum,size,parents,trashed,modifiedTime";
    private sealed record Metadata(CloudItem Item, string? ParentId, bool InTrash, EntityTagHeaderValue? ETag);

    public static bool IsItemId(string? id) => id is { Length: > 0 and <= 256 } &&
        id.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-');

    private static string ItemId(string id) => IsItemId(id) ? id : throw new InvalidDataException("Google Drive returned an invalid file identifier.");

    public async Task<GoogleDriveAccount> GetAccountAsync(CancellationToken token = default)
    {
        using var request = await RequestAsync(HttpMethod.Get, "https://www.googleapis.com/drive/v3/about?fields=user(permissionId,emailAddress)", token).ConfigureAwait(false);
        using var response = await client.SendAsync(request, token).ConfigureAwait(false);
        await CloudResponse.EnsureSuccessAsync(response, token).ConfigureAwait(false);
        using var json = await ReadJsonAsync(response, token).ConfigureAwait(false);
        var user = json.RootElement.GetProperty("user");
        string id = StringField(user, "permissionId") ?? throw new IOException("Google Drive could not confirm the account.");
        return new(id, StringField(user, "emailAddress"));
    }

    public async Task<(CloudItem Item, bool IsDriveRoot)> GetFolderAsync(string folderId, CancellationToken token = default)
    {
        var metadata = await GetMetadataAsync(folderId, token).ConfigureAwait(false);
        if (!metadata.Item.IsFolder || metadata.InTrash) throw new IOException("Select a Google Drive folder that is available to this app.");
        return (metadata.Item, metadata.ParentId is null);
    }

    public async Task<IReadOnlyList<CloudItem>> ListAsync(string folderId, CancellationToken token = default)
    {
        await GetFolderAsync(folderId, token).ConfigureAwait(false);
        string filter = Uri.EscapeDataString($"'{ItemId(folderId)}' in parents and trashed = false");
        string url = $"{FilesUrl}?q={filter}&fields=nextPageToken,files({Fields})&pageSize=1000&supportsAllDrives=true&includeItemsFromAllDrives=true";
        HashSet<string> pages = new(StringComparer.Ordinal);
        List<CloudItem> items = [];
        string? page = null;
        do
        {
            string address = page is null ? url : url + "&pageToken=" + Uri.EscapeDataString(page);
            using var request = await RequestAsync(HttpMethod.Get, address, token).ConfigureAwait(false);
            using var response = await client.SendAsync(request, token).ConfigureAwait(false);
            await CloudResponse.EnsureSuccessAsync(response, token).ConfigureAwait(false);
            using var json = await ReadJsonAsync(response, token).ConfigureAwait(false);
            items.AddRange(json.RootElement.GetProperty("files").EnumerateArray().Select(value => ReadMetadata(value).Item));
            page = StringField(json.RootElement, "nextPageToken");
            if (items.Count > 100_000 || page is not null && (!pages.Add(page) || pages.Count > 1000))
                throw new IOException("The Google Drive folder listing is too large or repeated.");
        } while (page is not null);
        return items;
    }

    public async Task<CloudItem?> FindDrawingAsync(string folderId, CloudItem drawing, CancellationToken token = default)
    {
        using var request = await RequestAsync(HttpMethod.Get, $"{FilesUrl}/{ItemId(drawing.Id)}?supportsAllDrives=true&fields={Fields}", token).ConfigureAwait(false);
        using var response = await client.SendAsync(request, token).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        await CloudResponse.EnsureSuccessAsync(response, token).ConfigureAwait(false);
        using var json = await ReadJsonAsync(response, token).ConfigureAwait(false);
        var metadata = ReadMetadata(json.RootElement);
        return !metadata.InTrash && !metadata.Item.IsFolder && metadata.Item.Id == drawing.Id &&
            metadata.Item.Name == drawing.Name && metadata.ParentId == folderId ? metadata.Item : null;
    }

    public Task<byte[]> DownloadAsync(CloudItem item, CancellationToken token = default) =>
        CloudResponse.DownloadAsync(client.Timeout, deadline => DownloadCoreAsync(item, deadline), token);

    private async Task<byte[]> DownloadCoreAsync(CloudItem item, CancellationToken token)
    {
        using var request = await RequestAsync(HttpMethod.Get, $"{FilesUrl}/{ItemId(item.Id)}?alt=media&supportsAllDrives=true", token).ConfigureAwait(false);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        await CloudResponse.EnsureSuccessAsync(response, token).ConfigureAwait(false);
        return await WebDavProvider.ReadDrawingAsync(response.Content, token).ConfigureAwait(false);
    }

    public async Task<CloudItem> UploadAsync(string folderId, string name, byte[] bytes, CloudItem? existing = null, CancellationToken token = default)
    {
        name = CloudResponse.Name(name);
        if (existing is null) await EnsureNameAvailableAsync(folderId, name, null, token).ConfigureAwait(false);
        var current = existing is null ? null : await GetCurrentAsync(existing, token).ConfigureAwait(false);
        string itemPath = existing is null ? "" : "/" + ItemId(existing.Id);
        using var request = await RequestAsync(existing is null ? HttpMethod.Post : HttpMethod.Patch,
            $"{UploadUrl}{itemPath}?uploadType=multipart&supportsAllDrives=true&fields={Fields}", token).ConfigureAwait(false);
        if (current?.ETag is { IsWeak: false } etag) request.Headers.IfMatch.Add(etag);
        var content = new MultipartContent("related");
        request.Content = content;
        content.Add(existing is null ? JsonContent.Create(new { name, parents = new[] { ItemId(folderId) } }) : JsonContent.Create(new { }));
        var media = new ByteArrayContent(bytes);
        media.Headers.ContentType = new("application/octet-stream");
        content.Add(media);
        return (await SendMetadataAsync(request, token).ConfigureAwait(false)).Item;
    }

    public async Task<CloudItem> CreateFolderAsync(string folderId, string name, CancellationToken token = default)
    {
        name = CloudResponse.Name(name);
        await EnsureNameAvailableAsync(folderId, name, null, token).ConfigureAwait(false);
        using var request = await RequestAsync(HttpMethod.Post, $"{FilesUrl}?supportsAllDrives=true&fields={Fields}", token).ConfigureAwait(false);
        request.Content = JsonContent.Create(new { name, mimeType = FolderMimeType, parents = new[] { ItemId(folderId) } });
        return (await SendMetadataAsync(request, token).ConfigureAwait(false)).Item;
    }

    public async Task DeleteAsync(CloudItem item, CancellationToken token = default)
    {
        if (item.IsFolder) throw new IOException("Use Google Drive to trash this folder. Some of its contents may not be visible in ExcalidrawZ.");
        var current = await GetCurrentAsync(item, token).ConfigureAwait(false);
        using var request = await RequestAsync(HttpMethod.Patch, $"{FilesUrl}/{ItemId(item.Id)}?supportsAllDrives=true&fields={Fields}", token).ConfigureAwait(false);
        request.Content = JsonContent.Create(new { trashed = true });
        if (current.ETag is { IsWeak: false } etag) request.Headers.IfMatch.Add(etag);
        await SendMetadataAsync(request, token).ConfigureAwait(false);
    }

    public async Task<CloudItem> MoveAsync(CloudItem item, string folderId, string name, CancellationToken token = default)
    {
        name = CloudResponse.Name(name);
        await EnsureNameAvailableAsync(folderId, name, item.Id, token).ConfigureAwait(false);
        var current = await GetCurrentAsync(item, token).ConfigureAwait(false);
        string url = $"{FilesUrl}/{ItemId(item.Id)}?supportsAllDrives=true&fields={Fields}";
        if (current.ParentId != folderId)
        {
            url += "&addParents=" + ItemId(folderId);
            if (current.ParentId is { Length: > 0 } parent) url += "&removeParents=" + ItemId(parent);
        }
        using var request = await RequestAsync(HttpMethod.Patch, url, token).ConfigureAwait(false);
        request.Content = JsonContent.Create(new { name });
        if (current.ETag is { IsWeak: false } etag) request.Headers.IfMatch.Add(etag);
        return (await SendMetadataAsync(request, token).ConfigureAwait(false)).Item;
    }

    public async Task<bool> ConfirmMissingItemRemovedAsync(CloudItem item, CancellationToken token = default)
    {
        using var request = await RequestAsync(HttpMethod.Get, $"{FilesUrl}/{ItemId(item.Id)}?fields=trashed&supportsAllDrives=true", token).ConfigureAwait(false);
        using var response = await client.SendAsync(request, token).ConfigureAwait(false);
        // With drive.file, lack of access and permanent deletion can both be 404.
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden) return false;
        await CloudResponse.EnsureSuccessAsync(response, token).ConfigureAwait(false);
        using var json = await ReadJsonAsync(response, token).ConfigureAwait(false);
        return json.RootElement.TryGetProperty("trashed", out var trashed) && trashed.ValueKind == JsonValueKind.True;
    }

    private async Task EnsureNameAvailableAsync(string folderId, string name, string? exceptId, CancellationToken token)
    {
        var children = await ListAsync(folderId, token).ConfigureAwait(false);
        if (children.Any(item => item.Id != exceptId && item.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            throw new CloudConflictException();
    }

    private async Task<Metadata> GetCurrentAsync(CloudItem expected, CancellationToken token)
    {
        var current = await GetMetadataAsync(expected.Id, token).ConfigureAwait(false);
        if (current.InTrash || expected.Version is null || current.Item.Version != expected.Version)
            throw new CloudConflictException();
        return current;
    }

    private async Task<Metadata> GetMetadataAsync(string id, CancellationToken token)
    {
        using var request = await RequestAsync(HttpMethod.Get, $"{FilesUrl}/{ItemId(id)}?supportsAllDrives=true&fields={Fields}", token).ConfigureAwait(false);
        return await SendMetadataAsync(request, token).ConfigureAwait(false);
    }

    private async Task<Metadata> SendMetadataAsync(HttpRequestMessage request, CancellationToken token)
    {
        using var response = await client.SendAsync(request, token).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new IOException("This item is unavailable. Grant access to it in Google Drive and try again.");
        await CloudResponse.EnsureSuccessAsync(response, token).ConfigureAwait(false);
        using var json = await ReadJsonAsync(response, token).ConfigureAwait(false);
        return ReadMetadata(json.RootElement) with { ETag = response.Headers.ETag };
    }

    private async Task<HttpRequestMessage> RequestAsync(HttpMethod method, string url, CancellationToken token)
    {
        string bearer = await accessToken(token).ConfigureAwait(false);
        return new(method, url) { Headers = { Authorization = new AuthenticationHeaderValue("Bearer", bearer) } };
    }

    private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response, CancellationToken token) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false));

    private static Metadata ReadMetadata(JsonElement value)
    {
        string id = ItemId(StringField(value, "id") ?? "");
        string name = CloudResponse.Name(StringField(value, "name") ?? "");
        string? version = StringField(value, "headRevisionId") ?? StringField(value, "sha256Checksum") ??
            StringField(value, "md5Checksum") ?? StringField(value, "version");
        _ = long.TryParse(StringField(value, "size"), NumberStyles.None, CultureInfo.InvariantCulture, out long size);
        string? parent = value.TryGetProperty("parents", out var parents) && parents.ValueKind == JsonValueKind.Array &&
            parents.GetArrayLength() > 0 ? parents[0].GetString() : null;
        bool trashed = value.TryGetProperty("trashed", out var flag) && flag.ValueKind == JsonValueKind.True;
        return new(new(id, name, StringField(value, "mimeType") == FolderMimeType, version, size,
            CloudResponse.ModifiedAtUtc(value, "modifiedTime")), parent, trashed, null);
    }

    private static string? StringField(JsonElement value, string property) =>
        value.TryGetProperty(property, out var field) && field.ValueKind == JsonValueKind.String ? field.GetString() : null;
}
