using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ExcalidrawZ.Storage.Cloud;

public sealed record OAuthPublicClient(string ClientId, Uri AuthorizationUri, Uri TokenUri, string Scope,
    Uri RedirectUri, bool DropboxOffline = false)
{
    public string? DesktopClientSecret { get; init; }
    public override string ToString() => $"OAuth client for {AuthorizationUri.Host}";
}

public enum GoogleDrivePickerMode { Folder, AdditionalItems }
public sealed record GoogleDriveAuthorization(CloudTokens Tokens, IReadOnlyList<string> PickedIds);

/// <summary>Public-client authorization code flow with PKCE.</summary>
public static class OAuthPkce
{
    public static async Task<CloudTokens> AuthorizeAsync(HttpClient client, OAuthPublicClient configuration,
        Func<Uri, Task> openBrowser, CancellationToken token = default)
        => await AuthorizeAsync(client, configuration, openBrowser, nativeCallbacks: null, token).ConfigureAwait(false);

    public static async Task<CloudTokens> AuthorizeAsync(HttpClient client, OAuthPublicClient configuration,
        Func<Uri, Task> openBrowser, NativeOAuthCallbackBroker? nativeCallbacks, CancellationToken token = default)
        => (await AuthorizeCoreAsync(client, configuration, openBrowser, nativeCallbacks, null, null, token).ConfigureAwait(false)).Tokens;

    public static async Task<GoogleDriveAuthorization> AuthorizeGoogleDriveAsync(HttpClient client, OAuthPublicClient configuration,
        Func<Uri, Task> openBrowser, GoogleDrivePickerMode mode, string? folderHint = null, CancellationToken token = default)
    {
        if (configuration.AuthorizationUri.Host != "accounts.google.com" || configuration.TokenUri.Host != "oauth2.googleapis.com" ||
            configuration.Scope != GoogleDriveProvider.Scope)
            throw new ArgumentException("Use the Google desktop OAuth configuration.", nameof(configuration));
        var result = await AuthorizeCoreAsync(client, configuration, openBrowser, null, mode, folderHint, token).ConfigureAwait(false);
        return new(result.Tokens, result.PickedIds);
    }

    private static async Task<(CloudTokens Tokens, IReadOnlyList<string> PickedIds)> AuthorizeCoreAsync(HttpClient client, OAuthPublicClient configuration,
        Func<Uri, Task> openBrowser, NativeOAuthCallbackBroker? nativeCallbacks, GoogleDrivePickerMode? picker,
        string? folderHint, CancellationToken token)
    {
        Validate(configuration);
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));
        bool native = picker is null && OAuthCallbackUri.IsNative(configuration.RedirectUri);
        if (native && nativeCallbacks is null) throw new InvalidOperationException("The native authorization receiver is not available.");
        string verifier = Base64Url(RandomNumberGenerator.GetBytes(48)), state = native ? nativeCallbacks!.CreateState() : Base64Url(RandomNumberGenerator.GetBytes(32));
        string challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        TcpListener? listener = null;
        try
        {
            if (!native)
            {
                listener = new(IPAddress.Loopback, picker is null ? configuration.RedirectUri.Port : 0);
                listener.Start();
                if (picker is not null)
                    configuration = configuration with { RedirectUri = new Uri($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}") };
            }
            var parameters = new Dictionary<string, string>
            {
                // Preserve registered spelling: System.Uri adds a trailing slash to
                // authority-only callbacks such as msal<client-id>://auth.
                ["client_id"] = configuration.ClientId, ["response_type"] = "code", ["redirect_uri"] = configuration.RedirectUri.OriginalString,
                ["scope"] = configuration.Scope, ["state"] = state, ["code_challenge"] = challenge, ["code_challenge_method"] = "S256",
            };
            if (configuration.DropboxOffline) parameters["token_access_type"] = "offline";
            if (picker is not null)
            {
                parameters["access_type"] = "offline";
                parameters["prompt"] = "consent";
                parameters["trigger_onepick"] = "true";
                parameters["allow_folder_selection"] = "true";
                parameters["allow_multiple"] = picker == GoogleDrivePickerMode.AdditionalItems ? "true" : "false";
                if (picker == GoogleDrivePickerMode.Folder) parameters["mimetypes"] = GoogleDriveProvider.FolderMimeType;
                if (picker == GoogleDrivePickerMode.Folder && folderHint is not null) parameters["file_ids"] = folderHint;
            }
            string query = string.Join('&', parameters.Select(pair => Uri.EscapeDataString(pair.Key) + "=" + Uri.EscapeDataString(pair.Value)));
            string separator = configuration.AuthorizationUri.Query.Length == 0 ? "?" : "&";
            Uri authorizationUri = new(configuration.AuthorizationUri.AbsoluteUri + separator + query);
            Uri callback = native
                ? await nativeCallbacks!.ReceiveAsync(authorizationUri, configuration.RedirectUri, state, openBrowser, timeout.Token).ConfigureAwait(false)
                : await ReceiveLoopbackAsync(listener!, authorizationUri, configuration.RedirectUri, state, openBrowser, timeout.Token).ConfigureAwait(false);
            if (!OAuthCallbackUri.Matches(callback, configuration.RedirectUri, state)) throw new IOException("The authorization response did not match this sign-in attempt.");
            var values = OAuthCallbackUri.ReadQuery(callback);
            if (values.TryGetValue("error", out string? error))
            {
                if (error == "access_denied") throw new OperationCanceledException("Authorization was cancelled.", token);
                throw OAuthProviderException.Create("Authorization callback", error, values.GetValueOrDefault("error_description"), [state, verifier]);
            }
            string[] pickedIds = picker is null ? [] : (values.GetValueOrDefault("picked_file_ids") ?? "")
                .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (picker is not null && pickedIds.Length == 0) throw new OperationCanceledException("No Google Drive items were selected.", token);
            if (pickedIds.Length > 500 || pickedIds.Any(id => !GoogleDriveProvider.IsItemId(id)) ||
                picker == GoogleDrivePickerMode.Folder && pickedIds.Length != 1)
                throw new InvalidDataException("Google Picker returned an invalid selection.");
            var tokens = await ExchangeAsync(client, configuration, new()
            {
                ["grant_type"] = "authorization_code", ["code"] = values["code"], ["code_verifier"] = verifier,
                ["redirect_uri"] = configuration.RedirectUri.OriginalString,
            }, timeout.Token).ConfigureAwait(false);
            return (tokens, pickedIds);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && timeout.IsCancellationRequested)
        { throw new TimeoutException("Sign-in timed out. Try again to open a new authorization page."); }
        finally { listener?.Stop(); }
    }

    private static async Task<Uri> ReceiveLoopbackAsync(TcpListener listener, Uri authorization, Uri expected, string state,
        Func<Uri, Task> openBrowser, CancellationToken token)
    {
        await openBrowser(authorization).ConfigureAwait(false);
        while (true)
        {
            using TcpClient callback = await listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
            using NetworkStream stream = callback.GetStream();
            using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(token); requestTimeout.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                byte[] header = new byte[16 * 1024]; int length = 0;
                while (length < header.Length)
                {
                    int read = await stream.ReadAsync(header.AsMemory(length), requestTimeout.Token).ConfigureAwait(false);
                    if (read == 0) break; length += read;
                    if (header.AsSpan(0, length).IndexOf("\r\n\r\n"u8) >= 0) break;
                }
                string[] request = Encoding.ASCII.GetString(header, 0, length).Split("\r\n", StringSplitOptions.None)[0].Split(' ');
                Uri? uri = request.Length == 3 && request[0] == "GET" && request[1].StartsWith('/') &&
                    !request[1].StartsWith("//", StringComparison.Ordinal) && Uri.TryCreate(expected, request[1], out var callbackUri) ? callbackUri : null;
                bool valid = uri is not null && OAuthCallbackUri.Matches(uri, expected, state);
                const string success = "<!doctype html><meta charset=utf-8><meta name=viewport content='width=device-width'><title>ExcalidrawZ</title><style>body{font:16px system-ui;max-width:32rem;margin:15vh auto;padding:2rem;color:#29232c;background:#f7f5f8}h1{font-size:1.6rem}</style><h1>Authorization received</h1><p>Return to ExcalidrawZ to finish connecting. You can close this tab.</p>";
                byte[] body = Encoding.UTF8.GetBytes(valid ? success : "This authorization link is invalid or expired. Return to ExcalidrawZ and try again.");
                string response = $"HTTP/1.1 {(valid ? "200 OK" : "400 Bad Request")}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length.ToString(CultureInfo.InvariantCulture)}\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nConnection: close\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(response), requestTimeout.Token).ConfigureAwait(false);
                await stream.WriteAsync(body, requestTimeout.Token).ConfigureAwait(false);
                if (valid) return uri!;
            }
            catch (Exception exception) when (exception is IOException or OperationCanceledException && !token.IsCancellationRequested) { }
        }
    }

    public static async Task<CloudTokens> RefreshAsync(HttpClient client, OAuthPublicClient configuration, CloudTokens tokens, CancellationToken token = default)
    {
        Validate(configuration);
        if (tokens.RefreshToken is null) throw new UnauthorizedAccessException("Connect this account again to renew authorization.");
        CloudTokens renewed = await ExchangeAsync(client, configuration, new() { ["grant_type"] = "refresh_token", ["refresh_token"] = tokens.RefreshToken }, token);
        return renewed with { RefreshToken = renewed.RefreshToken ?? tokens.RefreshToken, ProviderAccountId = tokens.ProviderAccountId };
    }

    private static async Task<CloudTokens> ExchangeAsync(HttpClient client, OAuthPublicClient configuration, Dictionary<string, string> fields, CancellationToken token)
    {
        fields["client_id"] = configuration.ClientId;
        if (!string.IsNullOrWhiteSpace(configuration.DesktopClientSecret)) fields["client_secret"] = configuration.DesktopClientSecret;
        using var request = new HttpRequestMessage(HttpMethod.Post, configuration.TokenUri) { Content = new FormUrlEncodedContent(fields) };
        HttpResponseMessage response;
        try { response = await client.SendAsync(request, token).ConfigureAwait(false); }
        catch (OperationCanceledException exception) when (!token.IsCancellationRequested)
        { throw new IOException("The account provider took too long to respond. Please try again.", exception); }
        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                string? error = "token_request_failed", description = null;
                string body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                if (body.Length <= 32 * 1024)
                {
                    try
                    {
                        using var failure = JsonDocument.Parse(body);
                        if (failure.RootElement.ValueKind == JsonValueKind.Object)
                        {
                            if (failure.RootElement.TryGetProperty("error", out var code) && code.ValueKind == JsonValueKind.String) error = code.GetString();
                            if (failure.RootElement.TryGetProperty("error_description", out var detail) && detail.ValueKind == JsonValueKind.String) description = detail.GetString();
                        }
                    }
                    catch (JsonException) { /* Non-OAuth responses report their HTTP status only. */ }
                }
                throw OAuthProviderException.Create("Token exchange", error, description,
                    fields.Where(pair => pair.Key is "code" or "code_verifier" or "refresh_token" or "client_secret").Select(pair => pair.Value), (int)response.StatusCode);
            }
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false));
            string access = json.RootElement.GetProperty("access_token").GetString() ?? throw new IOException("Authorization returned no access token.");
            double expires = json.RootElement.TryGetProperty("expires_in", out var seconds) ? seconds.GetDouble() : 3600;
            return new(access, json.RootElement.TryGetProperty("refresh_token", out var refresh) ? refresh.GetString() : null, DateTimeOffset.UtcNow.AddSeconds(Math.Clamp(expires, 30, 31_536_000)));
        }
    }
    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    private static void Validate(OAuthPublicClient client)
    {
        if (string.IsNullOrWhiteSpace(client.ClientId)) throw new InvalidOperationException("The Windows OAuth client ID has not been configured.");
        if (client.AuthorizationUri.Scheme != "https" || client.TokenUri.Scheme != "https" || client.AuthorizationUri.UserInfo.Length > 0 || client.TokenUri.UserInfo.Length > 0 ||
            client.AuthorizationUri.Fragment.Length > 0 || client.TokenUri.Fragment.Length > 0)
            throw new ArgumentException("Use HTTPS OAuth authorization and token endpoints.", nameof(client));
        OAuthCallbackUri.ValidateRedirect(client.RedirectUri);
    }
}
