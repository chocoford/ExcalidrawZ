using System.Text.Json;
using ExcalidrawZ.Storage.Cloud;

namespace ExcalidrawZ.App;

internal static class PrivateServiceConfiguration
{
    public static string Read(string key, string fallback = "")
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Config", "Secrets.json");
        if (!File.Exists(path)) return fallback;
        using JsonDocument configuration = JsonDocument.Parse(File.ReadAllText(path));
        return configuration.RootElement.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString())
            ? value.GetString()!.Trim() : fallback;
    }
    public static OAuthPublicClient CloudOAuth(string provider) => provider switch
    {
        "onedrive" => new(Read("ONEDRIVE_CLIENT_ID"), new Uri("https://login.microsoftonline.com/common/oauth2/v2.0/authorize"),
            new Uri("https://login.microsoftonline.com/common/oauth2/v2.0/token"), "offline_access Files.ReadWrite User.Read",
            new Uri(Read("ONEDRIVE_REDIRECT_URI", $"msal{Read("ONEDRIVE_CLIENT_ID")}://auth"))),
        "dropbox" => new(Read("DROPBOX_APP_KEY"), new Uri("https://www.dropbox.com/oauth2/authorize"), new Uri("https://api.dropboxapi.com/oauth2/token"),
            "account_info.read files.metadata.read files.content.read files.content.write",
            new Uri(Read("DROPBOX_REDIRECT_URI", $"db-{Read("DROPBOX_APP_KEY")}://2/token")), DropboxOffline: true),
        "googledrive" => new(Read("GOOGLE_DRIVE_CLIENT_ID"), new Uri("https://accounts.google.com/o/oauth2/v2/auth"),
            new Uri("https://oauth2.googleapis.com/token"), GoogleDriveProvider.Scope, new Uri("http://127.0.0.1:49152"))
            { DesktopClientSecret = Read("GOOGLE_DRIVE_CLIENT_SECRET") },
        _ => throw new ArgumentException("Choose an OAuth cloud provider.", nameof(provider)),
    };

    private static bool AiEndpointConfigured => Uri.TryCreate(Read("AI_BASE_URL"), UriKind.Absolute, out var uri) &&
        (uri.Scheme == "https" || uri.Scheme == "http" && uri.IsLoopback);
    internal static string ToolContractsDirectory => Path.Combine(AppContext.BaseDirectory, "Config", "ToolContracts");
    internal static bool BasicByokConfigured => ExcalidrawZ.Storage.AI.AiToolContracts.BasicAvailable(ToolContractsDirectory);
    internal static string DevelopmentAiAccessToken =>
#if DEBUG
        Read("AI_ACCESS_TOKEN");
#else
        string.Empty;
#endif

    public static bool AiConfigured => ExcalidrawZ.Storage.AI.AiToolContracts.AiAvailable(ToolContractsDirectory) && AiEndpointConfigured &&
        (DevelopmentAiAccessToken.Length > 0 ||
         !string.IsNullOrWhiteSpace(Read("AI_CLIENT_ID")) && HasHttpsEndpoint("AI_AUTH_URL") && HasHttpsEndpoint("AI_TOKEN_URL"));
    private static bool HasHttpsEndpoint(string key) => Uri.TryCreate(Read(key), UriKind.Absolute, out var uri) && uri.Scheme == "https";
    public static OAuthPublicClient AiOAuth() => new(Read("AI_CLIENT_ID"), new Uri(Read("AI_AUTH_URL")),
        new Uri(Read("AI_TOKEN_URL")), Read("AI_AUTH_SCOPES"), new Uri(Read("AI_REDIRECT_URI", "excalidrawz-auth://oauth/ai")));

    public static IEnumerable<OAuthPublicClient> NativeOAuthClients()
    {
        if (Read("ONEDRIVE_CLIENT_ID").Length > 0) yield return CloudOAuth("onedrive");
        if (Read("DROPBOX_APP_KEY").Length > 0) yield return CloudOAuth("dropbox");
        if (AiConfigured && Read("AI_CLIENT_ID").Length > 0) yield return AiOAuth();
    }
}
