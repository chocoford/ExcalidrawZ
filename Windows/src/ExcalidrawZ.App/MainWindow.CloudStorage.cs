using System.Collections.Concurrent;
using System.Text.Json;
using ExcalidrawZ.App.ViewModels;
using ExcalidrawZ.App.Views;
using ExcalidrawZ.Storage.Cloud;
using ExcalidrawZ.Storage.Documents;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Security.Credentials;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private const string CloudVaultResource = AppProfile.Name + ".Cloud";
    private static string CloudDataPath => Path.Combine(AppProfile.DataRoot, "cloud");
    private readonly HttpClient cloudHttp = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(60) };
    private readonly List<CloudConnection> cloudConnections = [];
    private readonly Dictionary<string, CloudSyncSession> cloudSyncSessions = [];
    private readonly CloudDownloadSlots cloudDownloadSlots = new();
    private volatile string? cloudEditorPath;
    private volatile string? openingCloudEditorPath;
    private volatile bool cloudEditorIsDirty;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> cloudTokenRefreshGates = new(StringComparer.Ordinal);
    private DispatcherQueueTimer? cloudTimer;
    private bool cloudConnectionsLoaded;
    private Action? refreshCloudAccounts;
    private static readonly (string Id, string Title, string Icon)[] CloudProviders =
    [
        ("onedrive", "OneDrive", "OneDrive"),
        ("googledrive", "Google Drive", "GoogleDrive"),
        ("dropbox", "Dropbox", "Dropbox"),
        ("webdav", "WebDAV", "WebDAV"),
    ];
    private static string CloudProviderName(string provider) => CloudProviders.Single(item => item.Id == provider).Title;
    private static bool CloudProviderConfigured(string provider) => provider switch
    {
        "webdav" => true,
        "onedrive" => PrivateServiceConfiguration.Read("ONEDRIVE_CLIENT_ID").Length > 0,
        "dropbox" => PrivateServiceConfiguration.Read("DROPBOX_APP_KEY").Length > 0,
        "googledrive" => PrivateServiceConfiguration.Read("GOOGLE_DRIVE_CLIENT_ID").Length > 0 &&
            PrivateServiceConfiguration.Read("GOOGLE_DRIVE_CLIENT_SECRET").Length > 0,
        _ => false,
    };
    private static CloudConnectionStore CloudCatalog => new(Path.Combine(CloudDataPath, "connections.json"), new AtomicFileDocumentStore());

    private sealed class CloudSyncSession(CloudConnection connection, CloudWorkspaceSynchronizer synchronizer) : IDisposable
    {
        private volatile string? preferredFolder;
        public volatile string? RequestedDrawing;
        public TaskCompletionSource? DrawingReady { get; set; }
        public Dictionary<string, Task<bool>> RequestedDownloads { get; } = new(StringComparer.OrdinalIgnoreCase);
        public volatile IReadOnlyList<string> RecentDrawings = Array.Empty<string>();
        public IReadOnlyDictionary<string, IReadOnlyList<DrawingBrowserEntry>>? RemoteCatalog { get; set; }
        public HashSet<string> SuppressedCatalogEntries { get; } = new(StringComparer.OrdinalIgnoreCase);
        public CloudConnection Connection { get; } = connection;
        public CloudWorkspaceSynchronizer Synchronizer { get; } = synchronizer;
        public CancellationTokenSource Cancellation { get; } = new();
        public Task Running { get; set; } = Task.CompletedTask;
        public Task DrawingCheck { get; set; } = Task.CompletedTask;
        public DateTimeOffset NextWorkspaceSync { get; set; }
        public DateTimeOffset NextDrawingCheck { get; set; }
        public string? LastCheckedDrawing { get; set; }
        public string? PendingDrawingReload { get; set; }
        public int Failures { get; set; }
        public DateTimeOffset NextAttempt { get; set; }
        public CloudSyncStateTracker State { get; } = new();
        public string? PreferredFolder { get => preferredFolder; set => preferredFolder = value; }
        public bool NeedsAuthorization { get; set; }
        public IReadOnlyList<CloudPendingConflict> PendingConflicts { get; set; } = [];
        public HashSet<Guid> NotifiedConflicts { get; } = [];
        public void Dispose() { Cancellation.Dispose(); Synchronizer.Dispose(); }
    }

    private async void CloudProvider_Click(object sender, RoutedEventArgs args)
    { if (sender is MenuFlyoutItem { Tag: string provider }) await RunCloudActionAsync(() => ConnectCloudStorageAsync(provider)); }

    private async Task RunCloudActionAsync(Func<Task> action)
    {
        try { await action(); }
        catch (OperationCanceledException) { }
        catch (Exception exception) { if (!isDisposed) await ShowErrorDialogAsync(AppText.Get("CloudStorage_9644abb"), exception.Message); }
        finally { if (!isDisposed) refreshCloudAccounts?.Invoke(); }
    }

    private async Task RestoreCloudStorageAsync()
    {
        if (!cloudNetworkSubscribed)
        { Windows.Networking.Connectivity.NetworkInformation.NetworkStatusChanged += CloudNetworkStatusChanged; cloudNetworkSubscribed = true; }
        try
        {
            cloudConnections.AddRange(await CloudCatalog.LoadAsync()); cloudConnectionsLoaded = true;
            foreach (var connection in cloudConnections) StartCloudConnection(connection);
            refreshCloudAccounts?.Invoke();
        }
        catch (Exception exception) { if (!isDisposed) ViewModel.StatusText = AppText.Get("CloudConnectionsCouldNotBe_7562b8a") + exception.Message; }
    }

    private string? CloudCredential(string id)
    {
        try { var credential = recoveryVault.Retrieve(CloudVaultResource, id); credential.RetrievePassword(); return credential.Password; }
        catch (System.Runtime.InteropServices.COMException) { return null; }
    }
    private void SaveCloudCredential(string id, string value) => recoveryVault.Add(new PasswordCredential(CloudVaultResource, id, value));

    private ICloudStorageProvider ProviderFor(CloudConnection connection)
    {
        if (connection.Provider == "webdav")
            return new WebDavProvider(cloudHttp, new Uri(connection.ServerUrl!), connection.Username ?? "", CloudCredential(connection.Id) ?? throw new UnauthorizedAccessException(AppText.Get("ReconnectThisWebDAVAccount_aba942f")));
        Task<string> Token(CancellationToken token) => CloudAccessTokenAsync(connection, token);
        return connection.Provider switch
        {
            "onedrive" => new OneDriveProvider(cloudHttp, Token),
            "dropbox" => new DropboxProvider(cloudHttp, Token),
            "googledrive" => new GoogleDriveProvider(cloudHttp, Token),
            _ => throw new IOException(AppText.Get("ThisCloudProviderIsUnavailable_a003834")),
        };
    }

    private async Task<string> CloudAccessTokenAsync(CloudConnection connection, CancellationToken token)
    {
        CloudTokens Read(out string saved)
        {
            saved = CloudCredential(connection.Id) ?? throw new UnauthorizedAccessException(AppText.Get("ReconnectThisCloudAccount_c9f5709"));
            return JsonSerializer.Deserialize<CloudTokens>(saved) ?? throw new UnauthorizedAccessException(AppText.Get("ReconnectThisCloudAccount_c9f5709"));
        }
        CloudTokens tokens = Read(out _);
        if (tokens.ExpiresAt > DateTimeOffset.UtcNow.AddMinutes(1) && !string.IsNullOrWhiteSpace(tokens.ProviderAccountId)) return tokens.AccessToken;
        var gate = cloudTokenRefreshGates.GetOrAdd(connection.Id, _ => new(1, 1));
        await gate.WaitAsync(token);
        try
        {
            tokens = Read(out string saved);
            CloudTokens current = await ResolveCloudTokenAsync(connection.Provider, tokens, token);
            if (current != tokens && string.Equals(CloudCredential(connection.Id), saved, StringComparison.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                SaveCloudCredential(connection.Id, JsonSerializer.Serialize(current));
            }
            return current.AccessToken;
        }
        finally { gate.Release(); }
    }

    private async Task<CloudTokens> ResolveCloudTokenAsync(string provider, CloudTokens tokens, CancellationToken token)
    {
        if (tokens.ExpiresAt <= DateTimeOffset.UtcNow.AddMinutes(1))
            tokens = await OAuthPkce.RefreshAsync(cloudHttp, PrivateServiceConfiguration.CloudOAuth(provider), tokens, token);
        if (provider is "onedrive" or "dropbox" && string.IsNullOrWhiteSpace(tokens.ProviderAccountId))
            tokens = await BindCloudTokenAsync(provider, tokens, token);
        return tokens;
    }

    private async Task<CloudTokens> BindCloudTokenAsync(string provider, CloudTokens tokens, CancellationToken token)
    {
        Task<string> AccessToken(CancellationToken _) => Task.FromResult(tokens.AccessToken);
        string accountId = provider == "onedrive"
            ? await new OneDriveProvider(cloudHttp, AccessToken).GetAccountDriveIdAsync(token)
            : await new DropboxProvider(cloudHttp, AccessToken).GetAccountIdAsync(token);
        return tokens with { ProviderAccountId = accountId };
    }

    private async Task ReconnectCloudAccountAsync(CloudConnection connection, CloudTokens authorized, CancellationToken token)
    {
        string? saved = CloudCredential(connection.Id);
        CloudTokens? original = saved is null ? null : JsonSerializer.Deserialize<CloudTokens>(saved);
        if (string.IsNullOrWhiteSpace(connection.ProviderAccountId) && original is not null && string.IsNullOrWhiteSpace(original.ProviderAccountId))
        {
            try
            {
                original = await ResolveCloudTokenAsync(connection.Provider, original, token);
                if (string.Equals(CloudCredential(connection.Id), saved, StringComparison.Ordinal))
                    SaveCloudCredential(connection.Id, JsonSerializer.Serialize(original));
            }
            catch (Exception exception) when (exception is IOException or HttpRequestException or UnauthorizedAccessException or JsonException)
            {
                throw new IOException(AppText.Get("CloudOriginalAccountUnavailable"), exception);
            }
        }
        string? accountId = connection.ProviderAccountId ?? original?.ProviderAccountId;
        if (string.IsNullOrWhiteSpace(accountId)) throw new IOException(AppText.Get("CloudOriginalAccountUnavailable"));
        CloudTokens baseline = original?.ProviderAccountId == accountId && original is not null
            ? original : authorized with { ProviderAccountId = accountId, RefreshToken = null };
        CloudTokens replacement = baseline.AcceptReconnect(authorized)
            ?? throw new UnauthorizedAccessException(AppText.Format("CloudReconnectSameAccount", CloudProviderName(connection.Provider)));

        // A running refresh must finish before we replace credentials for this cache.
        await StopCloudConnectionAsync(connection.Id);
        if (isDisposed || !cloudConnections.Contains(connection)) return;
        try
        {
            token.ThrowIfCancellationRequested();
            SaveCloudCredential(connection.Id, JsonSerializer.Serialize(replacement));
        }
        finally { StartCloudConnection(connection); }
        if (cloudSyncSessions.TryGetValue(connection.Id, out var session) && session.Running.IsCompleted)
            session.Running = SyncCloudSessionAsync(session);
    }

    private async Task ConnectCloudStorageAsync(string providerName, CloudConnection? reconnect = null)
    {
        if (providerName == "googledrive")
        {
            await ConnectGoogleDriveAsync(reconnect);
            return;
        }
        if (!CloudProviderConfigured(providerName))
        { await ShowCloudFormAsync(AppText.Get("ComingSoon_4f7d640"), new TextBlock { Text = AppText.Get("ThisCloudConnectionWillBe_1bcccfe"), TextWrapping = TextWrapping.Wrap }, AppText.Get("Done_11a6767")); return; }
        if (!cloudConnectionsLoaded) throw new IOException(AppText.Get("TheSavedCloudConnectionCatalog_a713ba1"));
        string id = reconnect?.Id ?? Guid.NewGuid().ToString("N");
        CloudConnection connection;
        ICloudStorageProvider? pickerProvider = null;
        CloudTokens? authorized = null;
        if (providerName == "webdav")
        {
            StackPanel body = new() { Spacing = 12, MinWidth = 280 };
            TextBox server = new() { Header = AppText.Get("ServerFolder_65d69ce"), PlaceholderText = "https://server.example/dav/", Text = reconnect?.ServerUrl ?? "" };
            TextBox username = new() { Header = AppText.Get("Username_e3b89e9"), Text = reconnect?.Username ?? "" }; PasswordBox password = new() { Header = AppText.Get("Password_e7cf3ef") };
            body.Children.Add(server); body.Children.Add(username); body.Children.Add(password);
            if (!await ShowCloudFormAsync(AppText.Get("ConnectWebDAV_30e87f0"), body, AppText.Get("Connect_1a2303e"))) return;
            if (!Uri.TryCreate(server.Text, UriKind.Absolute, out var address)) throw new ArgumentException("Enter a WebDAV folder address.");
            connection = new(id, providerName, "WebDAV", address.AbsoluteUri, address.AbsoluteUri, username.Text);
            if (reconnect is not null && (connection.ServerUrl != reconnect.ServerUrl || connection.Username != reconnect.Username))
                throw new InvalidOperationException(AppText.Get("ConnectANewWebDAVFolder_7fdcf9f"));
            // Validate before persisting the password or adding a connection.
            await new WebDavProvider(cloudHttp, address, username.Text, password.Password).ListAsync(address.AbsoluteUri);
            SaveCloudCredential(id, password.Password); password.Password = "";
        }
        else
        {
            OAuthPublicClient configuration = PrivateServiceConfiguration.CloudOAuth(providerName);
            string title = CloudProviderName(providerName);
            CloudTokens tokens = await AuthorizeAccountAsync(cloudHttp, configuration, title);
            authorized = await BindCloudTokenAsync(providerName, tokens, authorizationLifetime.Token);
            if (isDisposed) return;
            Activate();
            if (reconnect is not null)
            {
                await ReconnectCloudAccountAsync(reconnect, authorized, authorizationLifetime.Token);
                return;
            }
            connection = new(id, providerName, title, "root", ProviderAccountId: authorized.ProviderAccountId);
            Task<string> AccessToken(CancellationToken _) => Task.FromResult(tokens.AccessToken);
            pickerProvider = providerName == "onedrive"
                ? new OneDriveProvider(cloudHttp, AccessToken)
                : new DropboxProvider(cloudHttp, AccessToken);
        }
        if (reconnect is not null)
        {
            await StopCloudConnectionAsync(id); StartCloudConnection(reconnect); return;
        }
        using CloudFolderPickerView picker = new(pickerProvider ?? ProviderFor(connection));
        var selected = await PickCloudFolderAsync(picker, connection.RootId, "Root");
        if (selected is null) { if (authorized is null) RemoveCloudCredential(id); return; }
        connection = connection with
        {
            RootId = selected.Value.Id,
            DisplayName = selected.Value.Id == connection.RootId ? connection.DisplayName : $"{connection.DisplayName} · {selected.Value.Name}",
        };
        if (authorized is not null) SaveCloudCredential(id, JsonSerializer.Serialize(authorized));
        await AddAndOpenCloudConnectionAsync(connection);
    }

    private async Task AddAndOpenCloudConnectionAsync(CloudConnection connection)
    {
        await CloudCatalog.SaveAsync(cloudConnections.Append(connection));
        cloudConnections.Add(connection);
        StartCloudConnection(connection);
        Task opening = OpenLinkedFolderAsync(Path.Combine(CloudDataPath, connection.Id, "drawings"));
        if (cloudSyncSessions.TryGetValue(connection.Id, out var session) && session.Running.IsCompleted)
            session.Running = SyncCloudSessionAsync(session);
        await opening;
    }

    private async Task<(string Id, string Name)?> PickCloudFolderAsync(CloudFolderPickerView picker, string rootId, string name)
    {
        var xamlRoot = RootGrid.XamlRoot;
        ContentDialog dialog = new()
        {
            XamlRoot = xamlRoot, RequestedTheme = RootGrid.ActualTheme, Content = picker,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch,
        };
        dialog.Resources["ContentDialogMinWidth"] = 280d;
        dialog.Resources["ContentDialogMaxWidth"] = 640d;
        void UpdateLayout()
        {
            // ContentDialog reserves 24 DIPs on each side of its content.
            picker.Width = Math.Max(232, Math.Min(592, xamlRoot.Size.Width - 112));
            picker.Height = Math.Max(240, Math.Min(500, xamlRoot.Size.Height - 128));
        }
        void RootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => UpdateLayout();
        UpdateLayout();
        (string Id, string Name)? selected = null;
        picker.CloseRequested += (_, _) => dialog.Hide();
        picker.FolderSelected += (_, folder) => { selected = folder; dialog.Hide(); };
        dialog.Opened += async (_, _) => await picker.InitializeAsync(rootId, name);
        dialog.Closed += (_, _) => picker.Cancel();
        xamlRoot.Changed += RootChanged;
        try { await dialog.ShowAsync(); }
        finally { xamlRoot.Changed -= RootChanged; }
        return selected;
    }

    private async Task MoveDrawingWithinCloudAsync(SidebarDocumentItem document)
    {
        var session = CloudSessionForPath(document.Path) ?? throw new IOException(AppText.Get("ReconnectCloudStorageBeforeMoving_c843158"));
        string root = session.Synchronizer.CacheRoot;
        using CloudFolderPickerView picker = new(async (path, token) =>
        {
            if (!IsPathInside(path, root)) throw new IOException(AppText.Get("ChooseAFolderInThe_b988f6d"));
            var entries = await DrawingFileBrowser.ReadFolderAsync(path, token);
            return entries.Where(entry => entry.IsDirectory).Select(entry => new CloudItem(entry.Path, entry.Name, true, null)).ToArray();
        });
        var selected = await PickCloudFolderAsync(picker, root, session.Connection.GetLocationName(CloudProviderName(session.Connection.Provider)));
        if (selected is null || string.Equals(selected.Value.Id, Path.GetDirectoryName(document.Path), StringComparison.OrdinalIgnoreCase)) return;
        if (!ReferenceEquals(session, CloudSessionForPath(document.Path))) throw new IOException(AppText.Get("TheCloudConnectionChanged_4eb1f52"));
        await MoveDocumentAsync(document, selected.Value.Id);
    }

    private void StartCloudConnection(CloudConnection connection)
    {
        string cache = Path.Combine(CloudDataPath, connection.Id, "drawings"); Directory.CreateDirectory(cache);
        var provider = CloudProviders.Single(item => item.Id == connection.Provider);
        string locationName = connection.GetLocationName(provider.Title);
        AddLinkedFolderNavigationItem(locationName, cache);
        var root = FindLinkedFolderNavigationItem(cache);
        if (root is not null)
        {
            if (root.DataContext is SidebarLinkedFolderItem folder && folder.DisplayName != locationName)
            {
                // The local index may have restored the older label before the cloud catalog loaded.
                var renamed = folder with { DisplayName = locationName };
                root.DataContext = root.Tag = renamed;
                root.Content = locationName;
                RefreshDocumentDisplayLocations();
                if (!isTemporaryFileHome && IsPathInside(activeGroupPath, cache))
                    UpdateFileHomeBreadcrumb();
            }
            var icon = CreateCloudProviderIcon(provider.Icon);
            icon.Width = icon.Height = 18;
            root.Icon = icon;
            MenuFlyout menu = new();
            menu.Items.Add(MenuItem(AppText.Get("Reconnect_bf8a9ea"), "\uE8D7", async () => await RunCloudActionAsync(() => ConnectCloudStorageAsync(connection.Provider, connection))));
            if (connection.Provider == "googledrive")
                menu.Items.Add(MenuItem(AppText.Get("GrantAccessToFiles_d307bcf"), "\uE8D7", async () => await RunCloudActionAsync(() => GrantGoogleDriveAccessAsync(connection))));
            if (connection.Provider == "onedrive" || CloudTrashWebDestination.ForConnection(connection) is not null)
                menu.Items.Add(MenuItem(AppText.Get("OpenCloudRecycleBin_9cfbc16"), "\uE74D", async () => await RunCloudActionAsync(() => OpenCloudTrashAsync(connection))));
            menu.Items.Add(MenuItem(AppText.Get("Disconnect_acfc5be"), "\uE8BB", async () => await RunCloudActionAsync(() => DisconnectCloudAsync(connection)))); root.ContextFlyout = menu;
        }
        try
        {
            CloudWorkspaceSynchronizer sync = new(ProviderFor(connection), connection.RootId, cache,
                Path.Combine(CloudDataPath, connection.Id, "sync.json"), new AtomicFileDocumentStore(),
                documentSaveGate, documentTransitionGate, OnCloudCacheRelocatedAsync, cloudDownloadSlots);
            cloudSyncSessions[connection.Id] = new(connection, sync);
            cloudTimer ??= CreateCloudTimer(); cloudTimer.Start();
            QueueCloudStatusRefresh();
        }
        catch (Exception exception) { unavailableLinkedFolders[cache] = exception.Message; RefreshLinkedFolderAvailability(); }
    }

    private DispatcherQueueTimer CreateCloudTimer()
    {
        var timer = DispatcherQueue.CreateTimer(); timer.Interval = TimeSpan.FromSeconds(2);
        timer.Tick += (_, _) =>
        {
            var now = DateTimeOffset.UtcNow;
            foreach (var session in cloudSyncSessions.Values.ToArray())
            {
                if (session.NextAttempt > now) continue;
                if (session.Running.IsCompleted && session.NextWorkspaceSync <= now) session.Running = SyncCloudSessionAsync(session);
                if (session.DrawingCheck.IsCompleted && currentPage == MainPage.Canvas && currentCollaborationRoom is null &&
                    currentDocumentPath is { } path && IsPathInside(path, session.Synchronizer.CacheRoot) &&
                    (session.LastCheckedDrawing != path || session.NextDrawingCheck <= now))
                    session.DrawingCheck = CheckActiveCloudDrawingAsync(session, path);
            }
        };
        return timer;
    }

    private async Task OpenCloudTrashAsync(CloudConnection connection)
    {
        Uri? address = connection.Provider == "onedrive"
            ? CloudTrashWebDestination.ForOneDrive(await ((OneDriveProvider)ProviderFor(connection)).GetWebUrlAsync(connection.RootId))
            : CloudTrashWebDestination.ForConnection(connection);
        if (address is null || !await Windows.System.Launcher.LaunchUriAsync(address))
            throw new IOException(AppText.Get("TheCloudRecycleBinCould_53a00c2"));
    }
    private async Task SyncCloudSessionAsync(CloudSyncSession session)
    {
        if (isDisposed || session.Cancellation.IsCancellationRequested) return;
        session.NextWorkspaceSync = DateTimeOffset.UtcNow.AddSeconds(20);
        try
        {
            string? activePath = currentDocumentPath;
            long openIntentGeneration = documentOpenIntentGeneration;
            long openGeneration = documentOpenRequestGeneration;
            long navigationGeneration = linkedFolderNavigationGeneration;
            bool IsStillViewingDrawing() => !isDisposed && !session.Cancellation.IsCancellationRequested &&
                currentPage == MainPage.Canvas && currentCollaborationRoom is null && securityLockedDocumentPath is null &&
                openIntentGeneration == documentOpenIntentGeneration &&
                openGeneration == documentOpenRequestGeneration && navigationGeneration == linkedFolderNavigationGeneration &&
                string.Equals(activePath, currentDocumentPath, StringComparison.OrdinalIgnoreCase) &&
                activeFileOpenTransition is null && pendingDocumentLoad is null && !cloudConflictSheetOpen &&
                exportDialog is null && !isInsertDialogOpen;

            string cacheRoot = session.Synchronizer.CacheRoot;
            var options = new CloudSyncOptions(path =>
            {
                QueueCloudCacheAddition(path);
                if (session.RequestedDrawing is not null)
                    DispatcherQueue.TryEnqueue(() => CompleteCloudDrawingRequest(session, path));
            }, () => session.PreferredFolder, () => session.RequestedDrawing,
                catalog => DispatcherQueue.TryEnqueue(() => _ = PublishCloudCatalogAsync(session, catalog)),
                relative =>
                {
                    string path = Path.Combine(cacheRoot, relative.Replace('/', Path.DirectorySeparatorChar));
                    return string.Equals(path, cloudEditorPath, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(path, openingCloudEditorPath, StringComparison.OrdinalIgnoreCase);
                }, () => session.RecentDrawings);
            CloudSyncResult result = await session.Synchronizer.SyncWithOptionsAsync(options, new CloudProgress(update =>
            {
                if (session.State.Report(update)) QueueCloudStatusRefresh();
            }), session.Cancellation.Token);
            if (isDisposed || session.Cancellation.IsCancellationRequested) return;
            if (activePath is not null && result.Relocations is { } relocations)
                foreach (CloudCacheRelocation relocation in relocations)
                    activePath = relocation.DestinationFor(activePath) ?? activePath;
            session.PendingConflicts = await session.Synchronizer.ListConflictsAsync(session.Cancellation.Token);
            if (result.Conflicts.Count > 0) ViewModel.StatusText = AppText.Format("CloudDrawingsNeedAVersion_745fc0e", result.Conflicts.Count);
            await RefreshCloudCacheIndexAsync(session, result);
            unavailableLinkedFolders.Remove(session.Synchronizer.CacheRoot); RefreshLinkedFolderAvailability();
            session.Failures = 0; session.NextAttempt = DateTimeOffset.MinValue; session.NeedsAuthorization = false;
            session.State.Complete(result with { Conflicts = session.PendingConflicts.Select(item => item.RelativePath).ToArray() });
            if (activePath is not null && IsStillViewingDrawing() && !isInsertDialogOpen && exportDialog is null &&
                Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(RootGrid.XamlRoot).Count == 0)
            {
                var pending = FindCloudConflict(session, activePath, session.PendingConflicts);
                if (pending is not null && session.NotifiedConflicts.Add(pending.Id))
                    _ = RunCloudActionAsync(async () =>
                    {
                        if (await ReviewCloudConflictAsync(session, pending.Id, IsStillViewingDrawing) &&
                            IsStillViewingDrawing() && File.Exists(activePath))
                            await OpenDocumentAsync(activePath, forceReload: true, backgroundCloudRefresh: true);
                    });
            }
        }
        catch (OperationCanceledException) when (session.Cancellation.IsCancellationRequested) { }
        catch (Exception exception)
        {
            session.Failures = Math.Min(6, session.Failures + 1); session.NextAttempt = DateTimeOffset.UtcNow.AddSeconds(Math.Min(300, 5 * Math.Pow(2, session.Failures)));
            if (exception is CloudRateLimitedException { RetryAt: { } retryAt } && retryAt > session.NextAttempt)
                session.NextAttempt = retryAt;
            session.NeedsAuthorization = (session.Connection.Provider is "onedrive" or "dropbox") &&
                (exception is UnauthorizedAccessException or OAuthProviderException { ErrorCode: "invalid_grant" or "invalid_token" });
            if (session.NeedsAuthorization) session.NextAttempt = DateTimeOffset.MaxValue;
            session.State.Fail(exception.Message, exception is HttpRequestException { StatusCode: null } && !HasInternetConnection());
            if (!isDisposed) { unavailableLinkedFolders[session.Synchronizer.CacheRoot] = exception.Message; RefreshLinkedFolderAvailability(); }
        }
        finally { session.DrawingReady?.TrySetResult(); QueueCloudStatusRefresh(); }
    }

    private async Task StopCloudConnectionAsync(string id)
    {
        if (!cloudSyncSessions.Remove(id, out var session)) return;
        session.Cancellation.Cancel();
        await Task.WhenAll(session.RequestedDownloads.Values.Cast<Task>().Append(session.Running).Append(session.DrawingCheck))
            .ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);
        session.Dispose();
        QueueCloudStatusRefresh();
    }

    private void UpdateCloudEditorPath() => cloudEditorPath =
        currentPage == MainPage.Canvas && currentCollaborationRoom is null ? currentDocumentPath : null;
    private void RemoveCloudCredential(string id)
    {
        try { recoveryVault.Remove(recoveryVault.Retrieve(CloudVaultResource, id)); }
        catch (System.Runtime.InteropServices.COMException) { }
    }
    private async Task DisconnectCloudAsync(CloudConnection connection)
    {
        await StopCloudConnectionAsync(connection.Id);
        cloudConnections.RemoveAll(item => item.Id == connection.Id); await CloudCatalog.SaveAsync(cloudConnections); RemoveCloudCredential(connection.Id);
        string cache = Path.Combine(CloudDataPath, connection.Id, "drawings");
        if (FindLinkedFolderRoot(cache) is { } folder) await RemoveLinkedFolderAsync(folder);
    }
    private Views.ConnectedAccountsSettingsView CreateCloudStorageSettings()
    {
        Views.ConnectedAccountsSettingsView panel = new(CloudProviders.Select(item => (item.Id, item.Title,
            item.Id == "googledrive" || CloudProviderConfigured(item.Id))));
        panel.ConnectRequested += async provider => await RunCloudActionAsync(() => ConnectCloudStorageAsync(provider));
        panel.ReconnectRequested += async id => { if (cloudConnections.FirstOrDefault(item => item.Id == id) is { } connection) await RunCloudActionAsync(() => ConnectCloudStorageAsync(connection.Provider, connection)); };
        panel.DisconnectRequested += async id =>
        {
            if (cloudConnections.FirstOrDefault(item => item.Id == id) is not { } connection) return;
            ContentDialog confirm = new() { XamlRoot = RootGrid.XamlRoot, RequestedTheme = RootGrid.ActualTheme, Title = AppText.Get("DisconnectAccount_0d9d1fe"), Content = AppText.Get("ThisRemovesTheAccountIts_fff7861"), PrimaryButtonText = AppText.Get("Disconnect_acfc5be"), CloseButtonText = AppText.Get("Cancel") };
            DialogButtonRoles.Apply(confirm, destructive: true);
            if (await confirm.ShowAsync() == ContentDialogResult.Primary) await RunCloudActionAsync(() => DisconnectCloudAsync(connection));
        };
        refreshCloudAccounts = () =>
        {
            cloudAccountIndicators.Clear(); List<Views.ConnectedAccountSettingsItem> rows = [];
            foreach (var connection in cloudConnections.ToArray())
            {
                var indicator = new Views.CloudSyncStatusView { ShowText = true, ShowSynced = true, Status = cloudSyncSessions.TryGetValue(connection.Id, out var active) ? active.State.Summary : null };
                cloudAccountIndicators[connection.Id] = indicator;
                string providerName = CloudProviderName(connection.Provider);
                rows.Add(new(connection.Id, connection.GetLocationName(providerName), providerName, indicator));
            }
            panel.SetAccounts(rows);
        };
        refreshCloudAccounts(); return panel;
    }    private async Task DisposeCloudStorageAsync()
    {
        cloudConflictCancellation?.Cancel(); if (cloudConflictIdle is { } idle) await idle.Task;
        cloudTimer?.Stop(); foreach (var session in cloudSyncSessions.Values) session.Cancellation.Cancel();
        cloudStatusTimer?.Stop();
        if (cloudNetworkSubscribed) { Windows.Networking.Connectivity.NetworkInformation.NetworkStatusChanged -= CloudNetworkStatusChanged; cloudNetworkSubscribed = false; }
        foreach (var id in cloudSyncSessions.Keys.ToArray()) await StopCloudConnectionAsync(id); cloudHttp.Dispose();
    }
}
