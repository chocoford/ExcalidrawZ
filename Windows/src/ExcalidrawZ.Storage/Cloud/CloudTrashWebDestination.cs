namespace ExcalidrawZ.Storage.Cloud;

public static class CloudTrashWebDestination
{
    public static Uri? ForConnection(CloudConnection connection) => connection.Provider switch
    {
        "dropbox" => new("https://www.dropbox.com/deleted_files"),
        "googledrive" => new("https://drive.google.com/drive/trash"),
        "webdav" when Uri.TryCreate(connection.RootId, UriKind.Absolute, out var root) => ForWebDav(root),
        "webdav" when Uri.TryCreate(connection.ServerUrl, UriKind.Absolute, out var server) => ForWebDav(server),
        _ => null,
    };

    public static Uri? ForOneDrive(Uri? remote)
    {
        if (remote is null || remote.Scheme != Uri.UriSchemeHttps) return null;
        if (remote.Host.Equals("onedrive.live.com", StringComparison.OrdinalIgnoreCase))
        {
            var query = OAuthCallbackUri.ReadQuery(remote);
            string account = query.GetValueOrDefault("cid") ?? "";
            return new("https://onedrive.live.com/?id=root&qt=recyclebin" +
                (account.Length == 16 && account.All(Uri.IsHexDigit) ? "&cid=" + account : ""));
        }

        string[] domains = ["sharepoint.com", "sharepoint.us", "sharepoint.de", "sharepoint.cn", "sharepoint-mil.us"];
        if (!domains.Any(domain => remote.Host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase))) return null;
        var path = remote.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (path.FirstOrDefault()?.StartsWith(':') == true)
        {
            if (path.Length < 2 || path[1] != "r") return null;
            path = path.Skip(2).ToArray();
        }
        string prefix = "";
        if (path.FirstOrDefault()?.ToLowerInvariant() is "personal" or "sites" or "teams")
        {
            if (path.Length < 2) return null;
            prefix = "/" + path[0] + "/" + path[1];
        }
        return new UriBuilder(Uri.UriSchemeHttps, remote.Host) { Path = prefix + "/_layouts/15/RecycleBin.aspx" }.Uri;
    }

    private static Uri? ForWebDav(Uri root)
    {
        if (root.Scheme is not ("https" or "http")) return null;
        if (root.Host is "webdav.pcloud.com" or "ewebdav.pcloud.com") return new("https://my.pcloud.com/#page=trash");
        int endpoint = root.AbsolutePath.IndexOf("/remote.php/", StringComparison.Ordinal);
        return endpoint < 0 ? null : new UriBuilder(root.Scheme, root.Host, root.Port)
        { Path = root.AbsolutePath[..endpoint] + "/index.php/apps/files/trashbin" }.Uri;
    }
}
