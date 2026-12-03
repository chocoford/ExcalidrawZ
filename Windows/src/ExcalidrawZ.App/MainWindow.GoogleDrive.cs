using System.Text.Json;
using ExcalidrawZ.Storage.Cloud;
using Microsoft.UI.Xaml;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private async Task ConnectGoogleDriveAsync(CloudConnection? reconnect)
    {
        RequireGoogleDriveConfiguration();
        if (!cloudConnectionsLoaded) throw new IOException("The saved cloud connections could not be read.");
        var authorization = await AuthorizeGooglePickerAsync(GoogleDrivePickerMode.Folder, reconnect?.RootId);
        string folderId = authorization.PickedIds.Single();
        if (reconnect is not null && !folderId.Equals(reconnect.RootId, StringComparison.Ordinal))
            throw new IOException("Select the original Google Drive folder to reconnect it.");

        var provider = new GoogleDriveProvider(cloudHttp, _ => Task.FromResult(authorization.Tokens.AccessToken));
        var account = await provider.GetAccountAsync(authorizationLifetime.Token);
        var (folder, isDriveRoot) = await provider.GetFolderAsync(folderId, authorizationLifetime.Token);
        if (isDisposed) return;
        Activate();
        if (reconnect is not null)
        {
            await SaveGoogleDriveAuthorizationAsync(reconnect, account, authorization.Tokens);
            return;
        }
        if (cloudConnections.Any(connection => connection.Provider == "googledrive" &&
            connection.ProviderAccountId == account.Id && connection.RootId == folderId))
            throw new IOException("This Google Drive folder is already linked.");
        if (string.IsNullOrWhiteSpace(authorization.Tokens.RefreshToken))
            throw new IOException("Google Drive did not grant offline access. Connect again and confirm access.");

        string providerName = CloudProviderName("googledrive");
        CloudConnection link = new(Guid.NewGuid().ToString("N"), "googledrive",
            isDriveRoot ? providerName : $"{providerName} · {folder.Name}", folderId, ProviderAccountId: account.Id);
        SaveCloudCredential(link.Id, JsonSerializer.Serialize(authorization.Tokens));
        await AddAndOpenCloudConnectionAsync(link);
    }

    private async Task GrantGoogleDriveAccessAsync(CloudConnection connection)
    {
        RequireGoogleDriveConfiguration();
        var authorization = await AuthorizeGooglePickerAsync(GoogleDrivePickerMode.AdditionalItems);
        var provider = new GoogleDriveProvider(cloudHttp, _ => Task.FromResult(authorization.Tokens.AccessToken));
        var account = await provider.GetAccountAsync(authorizationLifetime.Token);
        await provider.GetFolderAsync(connection.RootId, authorizationLifetime.Token);
        if (isDisposed) return;
        Activate();
        await SaveGoogleDriveAuthorizationAsync(connection, account, authorization.Tokens);
    }

    private Task<GoogleDriveAuthorization> AuthorizeGooglePickerAsync(GoogleDrivePickerMode mode, string? folderHint = null)
    {
        var client = PrivateServiceConfiguration.CloudOAuth("googledrive");
        return AuthorizeInBrowserAsync("Google Drive",
            (open, token) => OAuthPkce.AuthorizeGoogleDriveAsync(cloudHttp, client, open, mode, folderHint, token));
    }

    private async Task SaveGoogleDriveAuthorizationAsync(CloudConnection connection, GoogleDriveAccount account, CloudTokens tokens)
    {
        if (connection.ProviderAccountId != account.Id)
            throw new UnauthorizedAccessException("Sign in with the Google account that was originally linked to this folder.");
        if (!cloudConnections.Contains(connection)) throw new IOException("This Google Drive folder is no longer linked.");
        if (string.IsNullOrWhiteSpace(tokens.RefreshToken))
        {
            string? saved = CloudCredential(connection.Id);
            var previous = saved is null ? null : JsonSerializer.Deserialize<CloudTokens>(saved);
            if (string.IsNullOrWhiteSpace(previous?.RefreshToken)) throw new IOException("Google Drive did not grant offline access. Connect again and confirm access.");
            tokens = tokens with { RefreshToken = previous.RefreshToken };
        }

        await StopCloudConnectionAsync(connection.Id);
        if (isDisposed || !cloudConnections.Contains(connection)) return;
        try { SaveCloudCredential(connection.Id, JsonSerializer.Serialize(tokens)); }
        finally { StartCloudConnection(connection); }
        if (cloudSyncSessions.TryGetValue(connection.Id, out var session) && session.Running.IsCompleted)
            session.Running = SyncCloudSessionAsync(session);
    }

    private static void RequireGoogleDriveConfiguration()
    {
        if (!CloudProviderConfigured("googledrive"))
            throw new InvalidOperationException("Google Drive sign-in hasn’t been configured for this build.");
    }

    private async void GrantGoogleDriveAccess_Click(object sender, RoutedEventArgs args)
    {
        if (CloudSessionForPath(activeGroupPath)?.Connection is { Provider: "googledrive" } connection)
            await RunCloudActionAsync(() => GrantGoogleDriveAccessAsync(connection));
    }
}
