using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Xml.Linq;

namespace ExcalidrawZ.Storage.Cloud;

public sealed class WebDavProvider : ICloudStorageProvider
{
    private readonly HttpClient client;
    private readonly Uri root;
    private readonly string authorization;

    public WebDavProvider(HttpClient client, Uri server, string username, string password)
    {
        if (server.Scheme is not ("https" or "http") || !string.IsNullOrEmpty(server.UserInfo) || !string.IsNullOrEmpty(server.Query) || !string.IsNullOrEmpty(server.Fragment))
            throw new ArgumentException("Enter an HTTP or HTTPS WebDAV folder address.", nameof(server));
        this.client = client; root = new Uri(server.AbsoluteUri.TrimEnd('/') + "/");
        authorization = Convert.ToBase64String(Encoding.UTF8.GetBytes(username + ":" + password));
    }

    public Task<IReadOnlyList<CloudItem>> ListAsync(string folderId, CancellationToken token = default) =>
        ReadItemsAsync(Resolve(folderId), children: true, token);

    public async Task<CloudItem?> FindDrawingAsync(string folderId, CloudItem drawing, CancellationToken token = default)
    {
        var items = await ReadItemsAsync(Resolve(drawing.Id), children: false, token).ConfigureAwait(false);
        return items.FirstOrDefault(item => !item.IsFolder && item.Id == drawing.Id && item.Name == drawing.Name);
    }

    private async Task<IReadOnlyList<CloudItem>> ReadItemsAsync(Uri uri, bool children, CancellationToken token)
    {
        using var request = Request(new HttpMethod("PROPFIND"), uri);
        request.Headers.Add("Depth", children ? "1" : "0");
        request.Content = new StringContent("<d:propfind xmlns:d=\"DAV:\"><d:prop><d:displayname/><d:resourcetype/><d:getetag/><d:getcontentlength/><d:getlastmodified/></d:prop></d:propfind>", Encoding.UTF8, "application/xml");
        using var response = await client.SendAsync(request, token);
        if (!children && response.StatusCode == System.Net.HttpStatusCode.NotFound) return [];
        await CloudResponse.EnsureSuccessAsync(response, token);
        using var stream = await response.Content.ReadAsStreamAsync(token);
        using var reader = System.Xml.XmlReader.Create(stream, new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 16 * 1024 * 1024 });
        XDocument document = XDocument.Load(reader); XNamespace dav = "DAV:";
        List<CloudItem> items = [];
        foreach (XElement item in document.Descendants(dav + "response"))
        {
            string? href = item.Element(dav + "href")?.Value;
            if (href is null) continue;
            Uri child = Resolve(new Uri(uri, href).AbsoluteUri);
            if ((child.AbsolutePath.TrimEnd('/') == uri.AbsolutePath.TrimEnd('/')) == children) continue;
            var prop = item.Elements(dav + "propstat").FirstOrDefault(element => element.Element(dav + "status")?.Value.Contains(" 200 ", StringComparison.Ordinal) == true)?.Element(dav + "prop");
            if (prop is null) continue;
            string name = Uri.UnescapeDataString(child.Segments.Last().TrimEnd('/'));
            CloudResponse.Name(name);
            bool folder = prop.Element(dav + "resourcetype")?.Element(dav + "collection") is not null;
            long.TryParse(prop.Element(dav + "getcontentlength")?.Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out long size);
            DateTime? modified = DateTimeOffset.TryParse(prop.Element(dav + "getlastmodified")?.Value,
                System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var parsed)
                ? parsed.UtcDateTime : null;
            items.Add(new(child.AbsoluteUri, name, folder, prop.Element(dav + "getetag")?.Value, size, modified));
        }
        return items;
    }

    public Task<byte[]> DownloadAsync(CloudItem item, CancellationToken token = default) =>
        CloudResponse.DownloadAsync(client.Timeout, deadline => DownloadCoreAsync(item, deadline), token);

    private async Task<byte[]> DownloadCoreAsync(CloudItem item, CancellationToken token)
    {
        using var request = Request(HttpMethod.Get, Resolve(item.Id));
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        await CloudResponse.EnsureSuccessAsync(response, token);
        return await ReadDrawingAsync(response.Content, token);
    }

    public async Task<CloudItem> UploadAsync(string folderId, string name, byte[] bytes, CloudItem? existing = null, CancellationToken token = default)
    {
        Uri uri = existing is null ? Child(folderId, name) : Resolve(existing.Id);
        using var request = Request(HttpMethod.Put, uri); request.Content = new ByteArrayContent(bytes);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        if (existing?.Version is { } version) request.Headers.TryAddWithoutValidation("If-Match", version);
        else request.Headers.TryAddWithoutValidation("If-None-Match", "*");
        using var response = await client.SendAsync(request, token); await CloudResponse.EnsureSuccessAsync(response, token);
        return new(uri.AbsoluteUri, name, false, response.Headers.ETag?.ToString(), bytes.LongLength);
    }

    public async Task<CloudItem> CreateFolderAsync(string folderId, string name, CancellationToken token = default)
    {
        Uri uri = Child(folderId, name, folder: true); using var request = Request(new HttpMethod("MKCOL"), uri);
        using var response = await client.SendAsync(request, token); await CloudResponse.EnsureSuccessAsync(response, token);
        return new(uri.AbsoluteUri, name, true, response.Headers.ETag?.ToString());
    }

    public async Task DeleteAsync(CloudItem item, CancellationToken token = default)
    {
        using var request = Request(HttpMethod.Delete, Resolve(item.Id));
        if (item.Version is { } version) request.Headers.TryAddWithoutValidation("If-Match", version);
        using var response = await client.SendAsync(request, token); await CloudResponse.EnsureSuccessAsync(response, token);
    }

    public bool HasStableItemIds => false;

    public string RelocateDescendantId(string itemId, string originalFolderId, string renamedFolderId)
    {
        string prefix = originalFolderId.TrimEnd('/') + "/";
        return itemId.StartsWith(prefix, StringComparison.Ordinal)
            ? renamedFolderId.TrimEnd('/') + "/" + itemId[prefix.Length..]
            : itemId;
    }

    public async Task<CloudItem> MoveAsync(CloudItem item, string folderId, string name, CancellationToken token = default)
    {
        Uri destination = Child(folderId, name, item.IsFolder);
        using var request = Request(new HttpMethod("MOVE"), Resolve(item.Id));
        request.Headers.Add("Destination", destination.AbsoluteUri); request.Headers.Add("Overwrite", "F");
        if (item.Version is { } version) request.Headers.TryAddWithoutValidation("If-Match", version);
        using var response = await client.SendAsync(request, token); await CloudResponse.EnsureSuccessAsync(response, token);
        return item with { Id = destination.AbsoluteUri, Name = name, Version = response.Headers.ETag?.ToString() };
    }

    private Uri Child(string parent, string name, bool folder = false) =>
        Resolve(Resolve(parent).AbsoluteUri.TrimEnd('/') + "/" + CloudResponse.Segment(CloudResponse.Name(name)) + (folder ? "/" : string.Empty));
    private HttpRequestMessage Request(HttpMethod method, Uri uri)
    {
        var request = new HttpRequestMessage(method, uri); request.Headers.Authorization = new AuthenticationHeaderValue("Basic", authorization); return request;
    }
    private Uri Resolve(string id)
    {
        Uri uri = string.IsNullOrEmpty(id) ? root : new Uri(root, id);
        if (uri.Scheme != root.Scheme || uri.Host != root.Host || uri.Port != root.Port || !string.IsNullOrEmpty(uri.UserInfo) ||
            !uri.AbsolutePath.StartsWith(root.AbsolutePath, StringComparison.Ordinal))
            throw new InvalidDataException("The WebDAV server returned an item outside the connected folder.");
        return uri;
    }
    internal static async Task<byte[]> ReadDrawingAsync(HttpContent content, CancellationToken token)
    {
        if (content.Headers.ContentLength > Documents.DrawingSceneImporter.MaximumBytes) throw new IOException("The cloud drawing is too large.");
        using var input = await content.ReadAsStreamAsync(token); using MemoryStream output = new();
        byte[] buffer = new byte[64 * 1024]; int count;
        while ((count = await input.ReadAsync(buffer, token)) > 0)
        {
            if (output.Length + count > Documents.DrawingSceneImporter.MaximumBytes) throw new IOException("The cloud drawing is too large.");
            await output.WriteAsync(buffer.AsMemory(0, count), token);
        }
        return output.ToArray();
    }
}
