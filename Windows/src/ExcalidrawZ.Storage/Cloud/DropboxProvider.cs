using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace ExcalidrawZ.Storage.Cloud;

public sealed class DropboxProvider(HttpClient client, Func<CancellationToken, Task<string>> accessToken) : ICloudStorageProvider, ICloudChangeFeed
{
    private static readonly TimeSpan MaximumRequestTime = TimeSpan.FromSeconds(25);
    private TimeSpan RequestTime => client.Timeout == Timeout.InfiniteTimeSpan || client.Timeout > MaximumRequestTime
        ? MaximumRequestTime : client.Timeout;

    public async Task<string> GetAccountIdAsync(CancellationToken token = default)
    {
        using var response = await JsonAsync("users/get_current_account", null, token);
        return CloudResponse.ReadAccountId(response.RootElement, "account_id");
    }

    public async Task<IReadOnlyList<CloudItem>> ListAsync(string folderId, CancellationToken token = default)
    {
        List<CloudItem> items = []; string path = "files/list_folder";
        object argument = new { path = folderId == "root" ? "" : folderId, recursive = false, include_deleted = false, limit = 1000 };
        while (true)
        {
            using var response = await JsonAsync(path, argument, token);
            items.AddRange(response.RootElement.GetProperty("entries").EnumerateArray().Select(Read));
            if (!response.RootElement.GetProperty("has_more").GetBoolean()) return items;
            if (items.Count > 100_000) throw new IOException("The folder contains too many items.");
            path = "files/list_folder/continue"; argument = new { cursor = response.RootElement.GetProperty("cursor").GetString() };
        }
    }

    public async Task<CloudItem?> FindDrawingAsync(string folderId, CloudItem drawing, CancellationToken token = default)
    {
        try
        {
            using var response = await JsonAsync("files/get_metadata", new { path = drawing.Id }, token);
            var item = Read(response.RootElement);
            if (item.IsFolder || item.Id != drawing.Id || item.Name != drawing.Name) return null;
            string path = CloudResponse.ReadAccountId(response.RootElement, "path_lower");
            int separator = path.LastIndexOf('/');
            if (separator < 0) return null;
            string parent = await FolderPathAsync(folderId, token);
            return path[..separator].Equals(parent, StringComparison.OrdinalIgnoreCase) ? item : null;
        }
        catch (CloudConflictException) { return null; }
    }

    async Task<string> ICloudChangeFeed.ResolveRootKeyAsync(string rootId, CancellationToken token)
    {
        if (rootId == "root") return "";
        using var response = await JsonAsync("files/get_metadata", new { path = rootId }, token);
        return CloudResponse.ReadAccountId(response.RootElement, "path_lower");
    }

    async Task<CloudChangePage> ICloudChangeFeed.ReadChangesAsync(string rootId, string? cursor, CancellationToken token)
    {
        string path = cursor is null ? "files/list_folder" : "files/list_folder/continue";
        object argument = cursor is null
            ? new { path = rootId == "root" ? "" : rootId, recursive = true, include_deleted = true, limit = 1000 }
            : new { cursor };
        using var response = await JsonAsync(path, argument, isChangeFeed: true, token);
        var root = response.RootElement;
        var changes = new List<CloudIndexChange>();
        foreach (var item in root.GetProperty("entries").EnumerateArray())
        {
            string key = CloudResponse.ReadAccountId(item, "path_lower");
            if (key.LastIndexOf('/') is < 0) throw new InvalidDataException("Dropbox returned an invalid item path.");
            changes.Add(item.GetProperty(".tag").GetString() == "deleted" ? new(key, null)
                : new(key, new(key, key[..key.LastIndexOf('/')], Read(item))));
        }
        return new(changes, CloudResponse.ReadAccountId(root, "cursor"), root.GetProperty("has_more").GetBoolean());
    }

    public Task<byte[]> DownloadAsync(CloudItem item, CancellationToken token = default) =>
        CloudResponse.DownloadAsync(RequestTime, deadline => DownloadCoreAsync(item, deadline), token);

    private async Task<byte[]> DownloadCoreAsync(CloudItem item, CancellationToken token)
    {
        using var request = await RequestAsync("https://content.dropboxapi.com/2/files/download", token);
        request.Headers.Add("Dropbox-API-Arg", JsonSerializer.Serialize(new { path = item.Id }));
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        await CloudResponse.EnsureSuccessAsync(response, token); return await WebDavProvider.ReadDrawingAsync(response.Content, token);
    }

    public Task<CloudItem> UploadAsync(string folderId, string name, byte[] bytes, CloudItem? existing = null, CancellationToken token = default) =>
        CloudResponse.WithDeadlineAsync(RequestTime, "The Dropbox upload timed out. Try again.",
            deadline => UploadCoreAsync(folderId, name, bytes, existing, deadline), token);

    private async Task<CloudItem> UploadCoreAsync(string folderId, string name, byte[] bytes, CloudItem? existing, CancellationToken token)
    {
        // Resolve an opaque folder ID to its current path instead of treating it as a local path.
        string parent = await FolderPathAsync(folderId, token);
        object mode = existing is null ? new Dictionary<string, string> { [".tag"] = "add" }
            : new Dictionary<string, string> { [".tag"] = "update", ["update"] = existing.Version ?? throw new CloudConflictException() };
        using var request = await RequestAsync("https://content.dropboxapi.com/2/files/upload", token);
        request.Headers.Add("Dropbox-API-Arg", JsonSerializer.Serialize(new { path = parent + "/" + CloudResponse.Name(name), mode, autorename = false, mute = false, strict_conflict = true }));
        request.Content = new ByteArrayContent(bytes); request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        using var response = await client.SendAsync(request, token); await CloudResponse.EnsureSuccessAsync(response, token);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token)); return Read(json.RootElement);
    }

    public async Task<CloudItem> CreateFolderAsync(string folderId, string name, CancellationToken token = default)
    {
        string parent = await FolderPathAsync(folderId, token);
        using var response = await JsonAsync("files/create_folder_v2", new { path = parent + "/" + CloudResponse.Name(name), autorename = false }, token);
        return Read(response.RootElement.GetProperty("metadata"));
    }
    public async Task DeleteAsync(CloudItem item, CancellationToken token = default)
    {
        using var response = await JsonAsync("files/delete_v2", new { path = item.Id, parent_rev = item.IsFolder ? null : item.Version }, token);
    }
    public async Task<CloudItem> MoveAsync(CloudItem item, string folderId, string name, CancellationToken token = default)
    {
        string parent = await FolderPathAsync(folderId, token);
        using var response = await JsonAsync("files/move_v2", new { from_path = item.Id, to_path = parent + "/" + CloudResponse.Name(name), autorename = false, allow_ownership_transfer = false }, token);
        return Read(response.RootElement.GetProperty("metadata"));
    }

    private async Task<string> FolderPathAsync(string id, CancellationToken token)
    {
        if (string.IsNullOrEmpty(id) || id == "root") return "";
        using var response = await JsonAsync("files/get_metadata", new { path = id }, token);
        if (response.RootElement.GetProperty(".tag").GetString() != "folder") throw new IOException("Choose a cloud folder.");
        return response.RootElement.GetProperty("path_display").GetString()!;
    }
    private async Task<HttpRequestMessage> RequestAsync(string url, CancellationToken token)
    {
        var request = new HttpMethod("POST"); var message = new HttpRequestMessage(request, url);
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await accessToken(token)); return message;
    }
    private Task<JsonDocument> JsonAsync(string path, object? argument, CancellationToken token) => JsonAsync(path, argument, false, token);

    private Task<JsonDocument> JsonAsync(string path, object? argument, bool isChangeFeed, CancellationToken token) =>
        CloudResponse.WithDeadlineAsync(RequestTime, "The Dropbox request timed out. Try again.",
            deadline => ReadJsonAsync(path, argument, isChangeFeed, deadline), token);

    private async Task<JsonDocument> ReadJsonAsync(string path, object? argument, bool isChangeFeed, CancellationToken token)
    {
        using var request = await RequestAsync("https://api.dropboxapi.com/2/" + path, token); request.Content = JsonContent.Create(argument);
        using var response = await client.SendAsync(request, token);
        if (isChangeFeed && response.StatusCode == HttpStatusCode.Conflict)
        {
            using var error = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
            if (error.RootElement.TryGetProperty("error", out var details) && details.TryGetProperty(".tag", out var tag) &&
                tag.GetString() == "reset") throw new CloudChangeCursorExpiredException();
        }
        if (isChangeFeed && response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound or HttpStatusCode.NotImplemented)
            throw new CloudChangeFeedUnavailableException();
        await CloudResponse.EnsureSuccessAsync(response, token);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
    }
    private static CloudItem Read(JsonElement item) => new(item.GetProperty("id").GetString()!, CloudResponse.Name(item.GetProperty("name").GetString()!),
        item.GetProperty(".tag").GetString() == "folder", item.TryGetProperty("rev", out var rev) ? rev.GetString() : null,
        item.TryGetProperty("size", out var size) ? size.GetInt64() : 0, CloudResponse.ModifiedAtUtc(item, "server_modified"));
}
