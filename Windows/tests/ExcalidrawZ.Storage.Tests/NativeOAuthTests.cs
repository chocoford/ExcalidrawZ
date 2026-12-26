using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ExcalidrawZ.Storage.Cloud;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Storage.Tests;

[TestClass]
public sealed class NativeOAuthTests
{
    private static readonly Uri DropboxRedirect = new("db-examplekey://2/token");

    [TestMethod]
    [DataRow("db-examplekey://2/token")]
    [DataRow("msal00000000-0000-0000-0000-000000000000://auth")]
    [DataRow("excalidrawz-auth://oauth/ai")]
    public void NativeRedirectsPreserveProviderCallback(string value)
    {
        Uri redirect = new(value);
        OAuthCallbackUri.ValidateRedirect(redirect);
        Assert.IsTrue(OAuthCallbackUri.IsNative(redirect));
        Assert.AreEqual(value, redirect.OriginalString);
    }

    [TestMethod]
    [DataRow("https://example.invalid/callback")]
    [DataRow("http://example.invalid/callback")]
    [DataRow("file:///C:/callback")]
    [DataRow("relative/callback")]
    [DataRow("db-examplekey://2/token?state=predefined")]
    [DataRow("db-examplekey://2/token#fragment")]
    [DataRow("db-examplekey://user@2/token")]
    public void InvalidRedirectsAreRejected(string value)
        => Assert.ThrowsExactly<ArgumentException>(() => OAuthCallbackUri.ValidateRedirect(new Uri(value, UriKind.RelativeOrAbsolute)));

    [TestMethod]
    [DataRow("db-examplekey://2/other?state=expected&code=code")]
    [DataRow("db-otherkey://2/token?state=expected&code=code")]
    [DataRow("db-examplekey://other/token?state=expected&code=code")]
    [DataRow("db-examplekey://2/token?state=wrong&code=code")]
    [DataRow("db-examplekey://2/token?state=expected&state=expected&code=code")]
    [DataRow("db-examplekey://2/token?state=expected&%63ode=code&code=second")]
    [DataRow("db-examplekey://2/token?state=expected&code=code&error=access_denied")]
    [DataRow("db-examplekey://2/token?state=expected&code=")]
    [DataRow("db-examplekey://2/token?state=expected&code=code#fragment")]
    public void CallbackValidationRejectsAmbiguousOrUnrelatedResponses(string value)
        => Assert.IsFalse(OAuthCallbackUri.Matches(new Uri(value), DropboxRedirect, "expected"));

    [TestMethod]
    public async Task PipeRoutesConcurrentRequestsOnlyToTheirOwningReceiver()
    {
        await using NativeOAuthCallbackBroker first = new();
        await using NativeOAuthCallbackBroker second = new();
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        string firstState = first.CreateState(), secondState = second.CreateState();
        Task<Uri> firstResponse = Receive(first, firstState, timeout.Token);
        Task<Uri> secondResponse = Receive(second, secondState, timeout.Token);
        Assert.IsFalse(first.TryReceive(Callback(secondState)));
        int foregroundOwner = 0;
        Assert.IsTrue(await NativeOAuthCallbackBroker.ForwardAsync(Callback(secondState), owner => foregroundOwner = owner, timeout.Token));
        Assert.AreEqual(Environment.ProcessId, foregroundOwner);
        Assert.AreEqual(Callback(secondState), await secondResponse);
        Assert.IsFalse(firstResponse.IsCompleted);
        Assert.IsTrue(await NativeOAuthCallbackBroker.ForwardAsync(Callback(firstState), token: timeout.Token));
        Assert.AreEqual(Callback(firstState), await firstResponse);
    }

    [TestMethod]
    public async Task InvalidCallbackDoesNotConsumePendingRequestAndReplayCannotBeAccepted()
    {
        await using NativeOAuthCallbackBroker broker = new();
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        List<NativeOAuthCallbackStatus> notifications = [];
        broker.CallbackReceived += (_, notification) => notifications.Add(notification.Status);
        string state = broker.CreateState(); Task<Uri> response = Receive(broker, state, timeout.Token);
        Assert.IsTrue(broker.TryReceive(new Uri($"db-examplekey://2/wrong?state={state}&code=code")));
        Assert.IsFalse(response.IsCompleted);
        Assert.IsTrue(broker.TryReceive(Callback(state)));
        await response;
        Assert.IsTrue(broker.TryReceive(Callback(state)));
        CollectionAssert.AreEqual(new[] { NativeOAuthCallbackStatus.Invalid, NativeOAuthCallbackStatus.Accepted, NativeOAuthCallbackStatus.Expired }, notifications);
    }

    [TestMethod]
    public async Task CancelledAttemptCannotCompleteItsReplacement()
    {
        await using NativeOAuthCallbackBroker broker = new();
        using CancellationTokenSource cancelled = new();
        string oldState = broker.CreateState(); Task<Uri> oldResponse = Receive(broker, oldState, cancelled.Token);
        await cancelled.CancelAsync();
        await Assert.ThrowsExactlyAsync<TaskCanceledException>(() => oldResponse);
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        string newState = broker.CreateState(); Task<Uri> replacement = Receive(broker, newState, timeout.Token);
        Assert.IsTrue(await NativeOAuthCallbackBroker.ForwardAsync(Callback(oldState), token: timeout.Token));
        Assert.IsFalse(replacement.IsCompleted);
        Assert.IsTrue(await NativeOAuthCallbackBroker.ForwardAsync(Callback(newState), token: timeout.Token));
        Assert.AreEqual(Callback(newState), await replacement);
    }

    [TestMethod]
    public async Task DisposingReceiverCancelsPendingAuthorization()
    {
        NativeOAuthCallbackBroker broker = new();
        Task<Uri> response = Receive(broker, broker.CreateState(), CancellationToken.None);
        await broker.DisposeAsync();
        await Assert.ThrowsExactlyAsync<TaskCanceledException>(() => response);
        await broker.DisposeAsync();
    }

    [TestMethod]
    [DataRow("db-examplekey://2/token")]
    [DataRow("msal00000000-0000-0000-0000-000000000000://auth")]
    [DataRow("excalidrawz-auth://oauth/ai")]
    public async Task NativeCodeExchangeKeepsPkceAndRegisteredCallback(string redirectValue)
    {
        Uri redirect = new(redirectValue);
        await using NativeOAuthCallbackBroker broker = new();
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        Dictionary<string, string>? authorization = null;
        using HttpClient http = new(new Handler(async request =>
        {
            Assert.AreEqual(new Uri("https://identity.invalid/token"), request.RequestUri);
            var fields = OAuthCallbackUri.ReadQuery(new Uri("https://identity.invalid/?" + await request.Content!.ReadAsStringAsync(timeout.Token)));
            Assert.AreEqual("authorization_code", fields["grant_type"]);
            Assert.AreEqual("code", fields["code"]); Assert.AreEqual("examplekey", fields["client_id"]);
            Assert.AreEqual(redirectValue, fields["redirect_uri"]);
            Assert.IsFalse(fields.ContainsKey("client_secret"));
            string challenge = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(fields["code_verifier"]))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            Assert.AreEqual(authorization!["code_challenge"], challenge);
            return TokenResponse();
        }));
        var result = await OAuthPkce.AuthorizeAsync(http, Client() with { RedirectUri = redirect }, async uri =>
        {
            authorization = OAuthCallbackUri.ReadQuery(uri);
            Assert.AreEqual("S256", authorization["code_challenge_method"]);
            Assert.AreEqual("code", authorization["response_type"]);
            Assert.AreEqual("offline", authorization["token_access_type"]);
            Assert.AreEqual("kept", authorization["existing"]);
            Assert.AreEqual(redirectValue, authorization["redirect_uri"]);
            Assert.IsTrue(await NativeOAuthCallbackBroker.ForwardAsync(new Uri(redirectValue + "?state=" + authorization["state"] + "&code=code"), token: timeout.Token));
        }, broker, timeout.Token);
        Assert.AreEqual("access", result.AccessToken); Assert.AreEqual("refresh", result.RefreshToken);
    }

    [TestMethod]
    public async Task ProviderCancellationNeverCallsTokenEndpoint()
    {
        await using NativeOAuthCallbackBroker broker = new();
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        using HttpClient http = new(new Handler(_ => throw new AssertFailedException("A denied request must not exchange a code.")));
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => OAuthPkce.AuthorizeAsync(http, Client(), uri =>
        {
            string state = OAuthCallbackUri.ReadQuery(uri)["state"];
            Assert.IsTrue(broker.TryReceive(new Uri($"{DropboxRedirect}?state={state}&error=access_denied")));
            return Task.CompletedTask;
        }, broker, timeout.Token));
    }

    [TestMethod]
    public async Task MicrosoftErrorCallbackKeepsReasonAfterNativeRelay()
    {
        Uri redirect = new("msal00000000-0000-0000-0000-000000000000://auth");
        await using NativeOAuthCallbackBroker broker = new();
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        NativeOAuthCallbackStatus? status = null;
        broker.CallbackReceived += (_, notification) => status = notification.Status;
        using HttpClient http = new(new Handler(_ => throw new AssertFailedException("An error callback must not reach token exchange.")));
        string? state = null;
        var failure = await Assert.ThrowsExactlyAsync<OAuthProviderException>(() => OAuthPkce.AuthorizeAsync(http, Client() with { RedirectUri = redirect }, async uri =>
        {
            state = OAuthCallbackUri.ReadQuery(uri)["state"];
            string reason = "AADSTS650057: Invalid resource. state=" + state + " callback=" + redirect + "?code=not-for-diagnostics";
            Assert.IsTrue(await NativeOAuthCallbackBroker.ForwardAsync(new Uri(redirect + "?state=" + state + "&error=invalid_resource&error_description=" + Uri.EscapeDataString(reason)), token: timeout.Token));
        }, broker, timeout.Token));
        Assert.AreEqual("invalid_resource", failure.ErrorCode);
        Assert.AreEqual(NativeOAuthCallbackStatus.Failed, status);
        StringAssert.Contains(failure.Message, "invalid_resource");
        StringAssert.Contains(failure.Diagnostics, "Authorization callback");
        StringAssert.Contains(failure.Diagnostics, "AADSTS650057: Invalid resource.");
        Assert.IsFalse(failure.Diagnostics.Contains(state!, StringComparison.Ordinal));
        Assert.IsFalse(failure.Diagnostics.Contains("not-for-diagnostics", StringComparison.Ordinal));
        Assert.IsFalse(failure.Diagnostics.Contains(redirect.Scheme, StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task TokenFailureKeepsMicrosoftReasonAndHidesCodeAndVerifier()
    {
        const string authorizationCode = "secret-authorization-code";
        await using NativeOAuthCallbackBroker broker = new();
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        string? verifier = null;
        using HttpClient http = new(new Handler(async request =>
        {
            var fields = OAuthCallbackUri.ReadQuery(new Uri("https://identity.invalid/?" + await request.Content!.ReadAsStringAsync(timeout.Token)));
            verifier = fields["code_verifier"];
            return new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent(JsonSerializer.Serialize(new
                {
                    error = "invalid_grant",
                    error_description = "AADSTS50148: PKCE validation failed. code=" + authorizationCode + " code_verifier=" + verifier,
                })),
            };
        }));
        var failure = await Assert.ThrowsExactlyAsync<OAuthProviderException>(() => OAuthPkce.AuthorizeAsync(http, Client(), uri =>
        {
            string state = OAuthCallbackUri.ReadQuery(uri)["state"];
            Assert.IsTrue(broker.TryReceive(new Uri(DropboxRedirect + "?state=" + state + "&code=" + authorizationCode)));
            return Task.CompletedTask;
        }, broker, timeout.Token));
        Assert.AreEqual("invalid_grant", failure.ErrorCode);
        StringAssert.Contains(failure.Diagnostics, "Token exchange");
        StringAssert.Contains(failure.Diagnostics, "HTTP status: 400");
        StringAssert.Contains(failure.Diagnostics, "AADSTS50148");
        Assert.IsFalse(failure.Diagnostics.Contains(authorizationCode, StringComparison.Ordinal));
        Assert.IsFalse(failure.Diagnostics.Contains(verifier!, StringComparison.Ordinal));
    }

    [TestMethod]
    [DataRow("<html>proxy error with private body</html>")]
    [DataRow("[]")]
    [DataRow("{\"error\":{},\"error_description\":[]}")]
    public async Task NonOAuthTokenFailureReportsStatusWithoutDumpingBody(string body)
    {
        using HttpClient http = new(new Handler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StringContent(body) })));
        var failure = await Assert.ThrowsExactlyAsync<OAuthProviderException>(() => OAuthPkce.RefreshAsync(http, Client(), new("expired", "refresh-secret", DateTimeOffset.UtcNow)));
        Assert.AreEqual("token_request_failed", failure.ErrorCode);
        StringAssert.Contains(failure.Diagnostics, "HTTP status: 502");
        Assert.IsFalse(failure.Diagnostics.Contains("private body", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task CallbackErrorWithoutDescriptionStillShowsErrorCode()
    {
        await using NativeOAuthCallbackBroker broker = new();
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        using HttpClient http = new();
        var failure = await Assert.ThrowsExactlyAsync<OAuthProviderException>(() => OAuthPkce.AuthorizeAsync(http, Client(), uri =>
        {
            Assert.IsTrue(broker.TryReceive(new Uri(DropboxRedirect + "?state=" + OAuthCallbackUri.ReadQuery(uri)["state"] + "&error=server_error")));
            return Task.CompletedTask;
        }, broker, timeout.Token));
        Assert.AreEqual("server_error", failure.ErrorCode);
        StringAssert.Contains(failure.Message, "server_error");
    }

    [TestMethod]
    public async Task CallbackDiagnosticsAreBounded()
    {
        await using NativeOAuthCallbackBroker broker = new();
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        using HttpClient http = new();
        var failure = await Assert.ThrowsExactlyAsync<OAuthProviderException>(() => OAuthPkce.AuthorizeAsync(http, Client(), uri =>
        {
            string state = OAuthCallbackUri.ReadQuery(uri)["state"];
            string reason = "AADSTS90000: " + new string('x', 5000);
            Assert.IsTrue(broker.TryReceive(new Uri(DropboxRedirect + "?state=" + state + "&error=invalid_request&error_description=" + Uri.EscapeDataString(reason))));
            return Task.CompletedTask;
        }, broker, timeout.Token));
        Assert.IsLessThan(2200, failure.Diagnostics.Length);
        StringAssert.Contains(failure.Diagnostics, "AADSTS90000");
    }

    [TestMethod]
    public async Task SuccessfulMicrosoftCallbackPreservesEncodedCodeAndIgnoresMetadata()
    {
        const string authorizationCode = "authorization+code/%value=&";
        Uri redirect = new("msal00000000-0000-0000-0000-000000000000://auth");
        await using NativeOAuthCallbackBroker broker = new();
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        using HttpClient http = new(new Handler(async request =>
        {
            var fields = OAuthCallbackUri.ReadQuery(new Uri("https://identity.invalid/?" + await request.Content!.ReadAsStringAsync(timeout.Token)));
            Assert.AreEqual(authorizationCode, fields["code"]);
            return TokenResponse();
        }));
        var tokens = await OAuthPkce.AuthorizeAsync(http, Client() with { RedirectUri = redirect }, async uri =>
        {
            string state = OAuthCallbackUri.ReadQuery(uri)["state"];
            Assert.IsTrue(await NativeOAuthCallbackBroker.ForwardAsync(new Uri(redirect + "?state=" + state + "&code=" + Uri.EscapeDataString(authorizationCode) + "&session_state=example&client_info=encoded-info"), token: timeout.Token));
        }, broker, timeout.Token);
        Assert.AreEqual("access", tokens.AccessToken);
    }

    [TestMethod]
    public async Task BrowserFailureCleansUpBeforeRetry()
    {
        await using NativeOAuthCallbackBroker broker = new();
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        using HttpClient http = new(new Handler(_ => Task.FromResult(TokenResponse())));
        string? oldState = null;
        await Assert.ThrowsExactlyAsync<IOException>(() => OAuthPkce.AuthorizeAsync(http, Client(), uri =>
        {
            oldState = OAuthCallbackUri.ReadQuery(uri)["state"];
            throw new IOException("Browser unavailable.");
        }, broker, timeout.Token));
        var result = await OAuthPkce.AuthorizeAsync(http, Client(), uri =>
        {
            string newState = OAuthCallbackUri.ReadQuery(uri)["state"];
            Assert.AreNotEqual(oldState, newState);
            Assert.IsTrue(broker.TryReceive(Callback(oldState!)));
            Assert.IsTrue(broker.TryReceive(Callback(newState)));
            return Task.CompletedTask;
        }, broker, timeout.Token);
        Assert.AreEqual("access", result.AccessToken);
    }

    [TestMethod]
    public async Task TokenRequestTimeoutIsRetryableAndDoesNotMasqueradeAsUserCancellation()
    {
        await using NativeOAuthCallbackBroker broker = new();
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        using HttpClient http = new(new Handler(_ => throw new TaskCanceledException("HTTP timeout")));
        await Assert.ThrowsExactlyAsync<IOException>(() => OAuthPkce.AuthorizeAsync(http, Client(), uri =>
        {
            Assert.IsTrue(broker.TryReceive(Callback(OAuthCallbackUri.ReadQuery(uri)["state"])));
            return Task.CompletedTask;
        }, broker, timeout.Token));
    }

    [TestMethod]
    public async Task ExistingRefreshTokenWorksWithNativeRedirectWithoutOpeningBrowser()
    {
        using HttpClient http = new(new Handler(async request =>
        {
            var fields = OAuthCallbackUri.ReadQuery(new Uri("https://identity.invalid/?" + await request.Content!.ReadAsStringAsync()));
            Assert.AreEqual("refresh_token", fields["grant_type"]);
            Assert.AreEqual("saved-refresh", fields["refresh_token"]);
            Assert.IsFalse(fields.ContainsKey("client_secret"));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"access_token":"renewed","expires_in":3600}""") };
        }));
        var result = await OAuthPkce.RefreshAsync(http, Client(), new("expired", "saved-refresh", DateTimeOffset.UtcNow.AddMinutes(-1), "original-account"));
        Assert.AreEqual("renewed", result.AccessToken); Assert.AreEqual("saved-refresh", result.RefreshToken);
        Assert.AreEqual("original-account", result.ProviderAccountId);
    }

    [TestMethod]
    public async Task ExplicitLoopbackOverrideStillRejectsWrongStateAndCompletes()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        using TcpListener reserve = new(IPAddress.Loopback, 0); reserve.Start();
        int port = ((IPEndPoint)reserve.LocalEndpoint).Port; reserve.Stop();
        Uri redirect = new($"http://localhost:{port}/oauth/callback");
        using HttpClient browser = new(new HttpClientHandler { UseProxy = false });
        using HttpClient tokenClient = new(new Handler(_ => Task.FromResult(TokenResponse())));
        Task? browserRequest = null;
        var result = await OAuthPkce.AuthorizeAsync(tokenClient, Client() with { RedirectUri = redirect }, uri =>
        {
            string state = OAuthCallbackUri.ReadQuery(uri)["state"];
            browserRequest = CompleteBrowserAsync(state);
            return Task.CompletedTask;
        }, timeout.Token);
        await browserRequest!; Assert.AreEqual("access", result.AccessToken);

        async Task CompleteBrowserAsync(string state)
        {
            using var invalid = await browser.GetAsync(redirect + "?state=wrong&code=code", timeout.Token);
            Assert.AreEqual(HttpStatusCode.BadRequest, invalid.StatusCode);
            using var success = await browser.GetAsync(redirect + "?state=" + state + "&code=code", timeout.Token);
            Assert.AreEqual(HttpStatusCode.OK, success.StatusCode);
            StringAssert.Contains(await success.Content.ReadAsStringAsync(timeout.Token), "Return to ExcalidrawZ");
        }
    }

    [TestMethod]
    public async Task NativeRedirectRequiresReceiverBeforeOpeningBrowser()
    {
        using HttpClient http = new();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => OAuthPkce.AuthorizeAsync(http, Client(), _ => throw new AssertFailedException("No receiver is available.")));
    }

    [TestMethod]
    [DataRow(GoogleDrivePickerMode.Folder, "picked-folder")]
    [DataRow(GoogleDrivePickerMode.AdditionalItems, "drawing-one,drawing-two")]
    public async Task GooglePickerReturnsSelectedItemsThroughTheDesktopCallback(GoogleDrivePickerMode mode, string pickedIds)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        using HttpClient browser = new(new HttpClientHandler { UseProxy = false });
        Dictionary<string, string>? parameters = null;
        using HttpClient tokenClient = new(new Handler(async request =>
        {
            Assert.AreEqual("oauth2.googleapis.com", request.RequestUri!.Host);
            var fields = OAuthCallbackUri.ReadQuery(new Uri("https://example.invalid/?" + await request.Content!.ReadAsStringAsync(timeout.Token)));
            Assert.AreEqual("fake-desktop-secret", fields["client_secret"]);
            Assert.AreEqual("authorization_code", fields["grant_type"]);
            Assert.AreEqual("picked-code", fields["code"]);
            Assert.AreEqual(parameters!["redirect_uri"], fields["redirect_uri"]);
            string challenge = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(fields["code_verifier"]))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            Assert.AreEqual(parameters["code_challenge"], challenge);
            return TokenResponse();
        }));
        OAuthPublicClient configuration = new("fake-desktop-id", new Uri("https://accounts.google.com/o/oauth2/v2/auth"),
            new Uri("https://oauth2.googleapis.com/token"), GoogleDriveProvider.Scope, new Uri("http://127.0.0.1:49152"))
        { DesktopClientSecret = "fake-desktop-secret" };
        Task? browserRequest = null;
        var result = await OAuthPkce.AuthorizeGoogleDriveAsync(tokenClient, configuration, uri =>
        {
            parameters = OAuthCallbackUri.ReadQuery(uri);
            Assert.AreEqual(GoogleDriveProvider.Scope, parameters["scope"]);
            Assert.AreEqual("true", parameters["trigger_onepick"]);
            Assert.AreEqual("true", parameters["allow_folder_selection"]);
            Assert.AreEqual("consent", parameters["prompt"]);
            Assert.AreEqual("offline", parameters["access_type"]);
            Assert.AreEqual(mode == GoogleDrivePickerMode.Folder ? "false" : "true", parameters["allow_multiple"]);
            Assert.AreEqual(mode == GoogleDrivePickerMode.Folder ? GoogleDriveProvider.FolderMimeType : null, parameters.GetValueOrDefault("mimetypes"));
            Assert.IsFalse(parameters.ContainsKey("client_secret"));
            browserRequest = CompletePickerAsync(parameters);
            return Task.CompletedTask;
        }, mode, token: timeout.Token);
        await browserRequest!;
        Assert.AreEqual("refresh", result.Tokens.RefreshToken);
        CollectionAssert.AreEqual(pickedIds.Split(','), result.PickedIds.ToArray());

        async Task CompletePickerAsync(Dictionary<string, string> request)
        {
            Uri redirect = new(request["redirect_uri"]);
            Assert.AreEqual("http", redirect.Scheme);
            Assert.AreEqual("127.0.0.1", redirect.Host);
            Assert.IsFalse(redirect.IsDefaultPort);
            string response = "&code=picked-code&picked_file_ids=" + Uri.EscapeDataString(pickedIds);
            using var invalid = await browser.GetAsync(redirect + "?state=wrong" + response, timeout.Token);
            Assert.AreEqual(HttpStatusCode.BadRequest, invalid.StatusCode);
            using var accepted = await browser.GetAsync(redirect + "?state=" + request["state"] + response, timeout.Token);
            Assert.AreEqual(HttpStatusCode.OK, accepted.StatusCode);
        }
    }

    private static OAuthPublicClient Client() => new("examplekey", new Uri("https://identity.invalid/authorize?existing=kept"), new Uri("https://identity.invalid/token"), "files.read", DropboxRedirect, DropboxOffline: true);
    private static Task<Uri> Receive(NativeOAuthCallbackBroker broker, string state, CancellationToken token)
        => broker.ReceiveAsync(new Uri("https://identity.invalid/authorize"), DropboxRedirect, state, _ => Task.CompletedTask, token);
    private static Uri Callback(string state) => new($"{DropboxRedirect}?state={state}&code=code");
    private static HttpResponseMessage TokenResponse() => new(HttpStatusCode.OK) { Content = new StringContent("""{"access_token":"access","refresh_token":"refresh","expires_in":3600}""") };
    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => respond(request);
    }
}
