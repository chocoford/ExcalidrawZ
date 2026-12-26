using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace ExcalidrawZ.Storage.Cloud;

public sealed class OneDriveProvider(HttpClient client, Func<CancellationToken, Task<string>> accessToken) : ICloudStorageProvider, ICloudChangeFeed
{
    private const string Api = "https://graph.microsoft.com/v1.0";
    private static string ItemPath(string id) => id == "root" ? "/me/drive/root" : "/me/drive/items/" + CloudResponse.Segment(id);

    public async Task<string> GetAccountDriveIdAsync(CancellationToken token = default)
    {
        using var request = await RequestAsync(HttpMethod.Get, Api + "/me/drive?$select=id", token);
        using var response = await client.SendAsync(request, token);
        await CloudResponse.EnsureSuccessAsync(response, token);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
        return CloudResponse.ReadAccountId(json.RootElement, "id");
    }

    public async Task<Uri?> GetWebUrlAsync(string itemId, CancellationToken token = default)
    {
        using var request = await RequestAsync(HttpMethod.Get, Api + ItemPath(itemId) + "?$select=webUrl", token);
        using var response = await client.SendAsync(request, token);
        await CloudResponse.EnsureSuccessAsync(response, token);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
        return json.RootElement.TryGetProperty("webUrl", out var value) && Uri.TryCreate(value.GetString(), UriKind.Absolute, out var uri) ? uri : null;
    }

    public async Task<IReadOnlyList<CloudItem>> ListAsync(string folderId, CancellationToken token = default)
    {
        string? url = Api + ItemPath(folderId) + "/children?$select=id,name,folder,eTag,size,lastModifiedDateTime&$top=200";
        List<CloudItem> items = [];
        while (url is not null)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.Host != "graph.microsoft.com")
                throw new InvalidDataException("The cloud service returned an invalid continuation address.");
            using var request = await RequestAsync(HttpMethod.Get, url, token);
            using var response = await client.SendAsync(request, token); await CloudResponse.EnsureSuccessAsync(response, token);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
            items.AddRange(json.RootElement.GetProperty("value").EnumerateArray().Select(Read));
            if (items.Count > 100_000) throw new IOException("The folder contains too many items.");
            url = json.RootElement.TryGetProperty("@odata.nextLink", out var next) ? next.GetString() : null;
        }
        return items;
    }

    public async Task<CloudItem?> FindDrawingAsync(string folderId, CloudItem drawing, CancellationToken token = default)
    {
        if (folderId == "root") return (await ListAsync(folderId, token)).FirstOrDefault(item => item.Id == drawing.Id && item.Name == drawing.Name && !item.IsFolder);
        using var request = await RequestAsync(HttpMethod.Get,
            Api + ItemPath(drawing.Id) + "?$select=id,name,folder,eTag,size,lastModifiedDateTime,parentReference", token);
        using var response = await client.SendAsync(request, token);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        await CloudResponse.EnsureSuccessAsync(response, token);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
        var item = Read(json.RootElement);
        return item.Id == drawing.Id && item.Name == drawing.Name && !item.IsFolder &&
            json.RootElement.GetProperty("parentReference").GetProperty("id").GetString() == folderId ? item : null;
    }

    async Task<string> ICloudChangeFeed.ResolveRootKeyAsync(string rootId, CancellationToken token)
    {
        if (rootId != "root") return rootId;
        using var request = await RequestAsync(HttpMethod.Get, Api + ItemPath(rootId) + "?$select=id", token);
        using var response = await client.SendAsync(request, token);
        await CloudResponse.EnsureSuccessAsync(response, token);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
        return CloudResponse.ReadAccountId(json.RootElement, "id");
    }

    async Task<CloudChangePage> ICloudChangeFeed.ReadChangesAsync(string rootId, string? cursor, CancellationToken token)
    {
        string url = cursor ?? Api + ItemPath(rootId) + "/delta";
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.IdnHost != "graph.microsoft.com" ||
            !uri.IsDefaultPort || uri.UserInfo.Length > 0)
            throw new InvalidDataException("The cloud service returned an invalid continuation address.");
        using var request = await RequestAsync(HttpMethod.Get, url, token);
        using var response = await client.SendAsync(request, token);
        if (response.StatusCode == HttpStatusCode.Gone) throw new CloudChangeCursorExpiredException();
        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotImplemented)
            throw new CloudChangeFeedUnavailableException();
        await CloudResponse.EnsureSuccessAsync(response, token);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
        var root = json.RootElement;
        var changes = new List<CloudIndexChange>();
        foreach (var item in root.GetProperty("value").EnumerateArray())
        {
            string id = CloudResponse.ReadAccountId(item, "id");
            if (item.TryGetProperty("deleted", out var deleted) && deleted.ValueKind != JsonValueKind.Null)
                changes.Add(new(id, null));
            else
            {
                if (!item.TryGetProperty("name", out _) ||
                    !(item.TryGetProperty("file", out _) || item.TryGetProperty("folder", out _)))
                    throw new InvalidDataException("Microsoft Graph returned an incomplete item in its change feed.");
                string parent = item.TryGetProperty("parentReference", out var reference) && reference.TryGetProperty("id", out var value)
                    ? value.GetString() ?? "" : "";
                changes.Add(new(id, new(id, parent, Read(item))));
            }
        }
        string? next = root.TryGetProperty("@odata.nextLink", out var nextLink) ? nextLink.GetString() : null;
        string? completed = root.TryGetProperty("@odata.deltaLink", out var deltaLink) ? deltaLink.GetString() : null;
        return new(changes, next ?? completed ?? throw new InvalidDataException("Microsoft Graph did not return a change cursor."), next is not null);
    }

    public Task<byte[]> DownloadAsync(CloudItem item, CancellationToken token = default) =>
        CloudResponse.DownloadAsync(client.Timeout, deadline => DownloadCoreAsync(item, deadline), token);

    private async Task<byte[]> DownloadCoreAsync(CloudItem item, CancellationToken token)
    {
        using var request = await RequestAsync(HttpMethod.Get, Api + ItemPath(item.Id) + "/content", token);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
        {
            Uri uri = response.Headers.Location ?? throw new IOException("The download address is missing.");
            if (uri.Scheme != "https") throw new IOException("The cloud download address must use HTTPS.");
            // Never forward the Graph bearer token to a storage/CDN download URL.
            using var download = new HttpRequestMessage(HttpMethod.Get, uri);
            using var content = await client.SendAsync(download, HttpCompletionOption.ResponseHeadersRead, token);
            await CloudResponse.EnsureSuccessAsync(content, token); return await WebDavProvider.ReadDrawingAsync(content.Content, token);
        }
        await CloudResponse.EnsureSuccessAsync(response, token); return await WebDavProvider.ReadDrawingAsync(response.Content, token);
    }

    public async Task<CloudItem> UploadAsync(string folderId, string name, byte[] bytes, CloudItem? existing = null, CancellationToken token = default)
    {
        name = CloudResponse.Name(name.Trim());
        string url = existing is null ? Api + ItemPath(folderId) + ":/" + CloudResponse.Segment(name) + ":/content?@microsoft.graph.conflictBehavior=fail"
            : Api + ItemPath(existing.Id) + "/content";
        using var request = await RequestAsync(HttpMethod.Put, url, token);
        if (existing is not null) request.Headers.TryAddWithoutValidation("If-Match", existing.Version ?? throw new CloudConflictException());
        request.Content = new ByteArrayContent(bytes); request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        return await SendItemAsync(request, token);
    }

    public async Task<CloudItem> CreateFolderAsync(string folderId, string name, CancellationToken token = default)
    {
        name = CloudResponse.Name(name.Trim());
        using var request = await RequestAsync(HttpMethod.Post, Api + ItemPath(folderId) + "/children", token);
        request.Content = JsonContent.Create(new Dictionary<string, object> { ["name"] = CloudResponse.Name(name), ["folder"] = new { }, ["@microsoft.graph.conflictBehavior"] = "fail" });
        return await SendItemAsync(request, token);
    }

    public async Task DeleteAsync(CloudItem item, CancellationToken token = default)
    {
        using var request = await RequestAsync(HttpMethod.Delete, Api + ItemPath(item.Id), token);
        if (item.Version is { } version) request.Headers.TryAddWithoutValidation("If-Match", version);
        using var response = await client.SendAsync(request, token); await CloudResponse.EnsureSuccessAsync(response, token);
    }

    public async Task<CloudItem> MoveAsync(CloudItem item, string folderId, string name, CancellationToken token = default)
    {
        name = CloudResponse.Name(name.Trim());
        using var request = await RequestAsync(HttpMethod.Patch, Api + ItemPath(item.Id), token);
        request.Content = JsonContent.Create(new { parentReference = new { id = folderId }, name = CloudResponse.Name(name) });
        if (item.Version is { } version) request.Headers.TryAddWithoutValidation("If-Match", version);
        return await SendItemAsync(request, token);
    }

    private async Task<HttpRequestMessage> RequestAsync(HttpMethod method, string url, CancellationToken token)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await accessToken(token)); return request;
    }
    private async Task<CloudItem> SendItemAsync(HttpRequestMessage request, CancellationToken token)
    {
        using var response = await client.SendAsync(request, token); await CloudResponse.EnsureSuccessAsync(response, token);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token)); return Read(json.RootElement);
    }
    private static CloudItem Read(JsonElement item) => new(item.GetProperty("id").GetString()!, CloudResponse.Name(item.GetProperty("name").GetString()!),
        item.TryGetProperty("folder", out _), item.TryGetProperty("eTag", out var version) ? version.GetString() : null,
        item.TryGetProperty("size", out var size) ? size.GetInt64() : 0, CloudResponse.ModifiedAtUtc(item, "lastModifiedDateTime"));
}
