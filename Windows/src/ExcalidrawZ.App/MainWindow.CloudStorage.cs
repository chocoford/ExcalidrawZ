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
    private static string CloudDataPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ExcalidrawZ", "cloud");
    private readonly HttpClient cloudHttp = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(60) };
    private readonly List<CloudConnection> cloudConnections = [];
    private readonly Dictionary<string, CloudSyncSession> cloudSyncSessions = [];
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
        public CloudConnection Connection { get; } = connection;
        public CloudWorkspaceSynchronizer Synchronizer { get; } = synchronizer;
        public CancellationTokenSource Cancellation { get; } = new();
        public Task Running { get; set; } = Task.CompletedTask;
        public int Failures { get; set; }
        public DateTimeOffset NextAttempt { get; set; }
        public CloudSyncStateTracker State { get; } = new();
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
        catch (Exception exception) { if (!isDisposed) await ShowErrorDialogAsync("Cloud storage", exception.Message); }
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
        catch (Exception exception) { if (!isDisposed) ViewModel.StatusText = "Cloud connections could not be restored: " + exception.Message; }
    }

    private string? CloudCredential(string id)
    {
        try { var credential = recoveryVault.Retrieve("ExcalidrawZ.Cloud", id); credential.RetrievePassword(); return credential.Password; }
        catch (System.Runtime.InteropServices.COMException) { return null; }
    }
    private void SaveCloudCredential(string id, string value) => recoveryVault.Add(new PasswordCredential("ExcalidrawZ.Cloud", id, value));

    private ICloudStorageProvider ProviderFor(CloudConnection connection)
    {
        if (connection.Provider == "webdav")
            return new WebDavProvider(cloudHttp, new Uri(connection.ServerUrl!), connection.Username ?? "", CloudCredential(connection.Id) ?? throw new UnauthorizedAccessException("Reconnect this WebDAV account."));
        Task<string> Token(CancellationToken token) => CloudAccessTokenAsync(connection, token);
        return connection.Provider switch
        {
            "onedrive" => new OneDriveProvider(cloudHttp, Token),
            "dropbox" => new DropboxProvider(cloudHttp, Token),
            "googledrive" => new GoogleDriveProvider(cloudHttp, Token),
            _ => throw new IOException("This cloud provider is unavailable."),
        };
    }

    private async Task<string> CloudAccessTokenAsync(CloudConnection connection, CancellationToken token)
    {
        string saved = CloudCredential(connection.Id) ?? throw new UnauthorizedAccessException("Reconnect this cloud account.");
        var tokens = JsonSerializer.Deserialize<CloudTokens>(saved) ?? throw new UnauthorizedAccessException("Reconnect this cloud account.");
        if (tokens.ExpiresAt <= DateTimeOffset.UtcNow.AddMinutes(1))
        {
            tokens = await OAuthPkce.RefreshAsync(cloudHttp, PrivateServiceConfiguration.CloudOAuth(connection.Provider), tokens, token);
            SaveCloudCredential(connection.Id, JsonSerializer.Serialize(tokens));
        }
        return tokens.AccessToken;
    }

    private async Task ConnectCloudStorageAsync(string providerName, CloudConnection? reconnect = null)
    {
        if (providerName == "googledrive")
        {
            await ConnectGoogleDriveAsync(reconnect);
            return;
        }
        if (!CloudProviderConfigured(providerName))
        { await ShowCloudFormAsync("Coming soon", new TextBlock { Text = "This cloud connection will be available in a future update.", TextWrapping = TextWrapping.Wrap }, "Done"); return; }
        if (!cloudConnectionsLoaded) throw new IOException("The saved cloud connection catalog could not be read. Restart the app before connecting an account.");
        string id = reconnect?.Id ?? Guid.NewGuid().ToString("N");
        CloudConnection connection;
        if (providerName == "webdav")
        {
            StackPanel body = new() { Spacing = 12, MinWidth = 280 };
            TextBox server = new() { Header = "Server folder", PlaceholderText = "https://server.example/dav/", Text = reconnect?.ServerUrl ?? "" };
            TextBox username = new() { Header = "Username", Text = reconnect?.Username ?? "" }; PasswordBox password = new() { Header = "Password" };
            body.Children.Add(server); body.Children.Add(username); body.Children.Add(password);
            if (!await ShowCloudFormAsync("Connect WebDAV", body, "Connect")) return;
            if (!Uri.TryCreate(server.Text, UriKind.Absolute, out var address)) throw new ArgumentException("Enter a WebDAV folder address.");
            connection = new(id, providerName, "WebDAV", address.AbsoluteUri, address.AbsoluteUri, username.Text);
            if (reconnect is not null && (connection.ServerUrl != reconnect.ServerUrl || connection.Username != reconnect.Username))
                throw new InvalidOperationException("Connect a new WebDAV folder to change its server or account.");
            // Validate before persisting the password or adding a connection.
            await new WebDavProvider(cloudHttp, address, username.Text, password.Password).ListAsync(address.AbsoluteUri);
            SaveCloudCredential(id, password.Password); password.Password = "";
        }
        else
        {
            OAuthPublicClient configuration = PrivateServiceConfiguration.CloudOAuth(providerName);
            CloudTokens tokens = await AuthorizeAccountAsync(cloudHttp, configuration, providerName == "onedrive" ? "OneDrive" : "Dropbox");
            SaveCloudCredential(id, JsonSerializer.Serialize(tokens)); Activate();
            connection = new(id, providerName, providerName == "onedrive" ? "OneDrive" : "Dropbox", "root");
        }
        if (reconnect is not null)
        {
            await StopCloudConnectionAsync(id); StartCloudConnection(reconnect); return;
        }
        using CloudFolderPickerView picker = new(ProviderFor(connection));
        var selected = await PickCloudFolderAsync(picker, connection.RootId, "Root");
        if (selected is null) { RemoveCloudCredential(id); return; }
        connection = connection with
        {
            RootId = selected.Value.Id,
            DisplayName = selected.Value.Id == connection.RootId ? connection.DisplayName : $"{connection.DisplayName} · {selected.Value.Name}",
        };
        await AddAndOpenCloudConnectionAsync(connection);
    }

    private async Task AddAndOpenCloudConnectionAsync(CloudConnection connection)
    {
        await CloudCatalog.SaveAsync(cloudConnections.Append(connection));
        cloudConnections.Add(connection);
        StartCloudConnection(connection);
        await OpenLinkedFolderAsync(Path.Combine(CloudDataPath, connection.Id, "drawings"));
        if (cloudSyncSessions.TryGetValue(connection.Id, out var session) && session.Running.IsCompleted)
            session.Running = SyncCloudSessionAsync(session);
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
        var session = CloudSessionForPath(document.Path) ?? throw new IOException("Reconnect cloud storage before moving this drawing.");
        string root = session.Synchronizer.CacheRoot;
        using CloudFolderPickerView picker = new(async (path, token) =>
        {
            if (!IsPathInside(path, root)) throw new IOException("Choose a folder in the same cloud connection.");
            var entries = await DrawingFileBrowser.ReadFolderAsync(path, token);
            return entries.Where(entry => entry.IsDirectory).Select(entry => new CloudItem(entry.Path, entry.Name, true, null)).ToArray();
        });
        var selected = await PickCloudFolderAsync(picker, root, session.Connection.GetLocationName(CloudProviderName(session.Connection.Provider)));
        if (selected is null || string.Equals(selected.Value.Id, Path.GetDirectoryName(document.Path), StringComparison.OrdinalIgnoreCase)) return;
        if (!ReferenceEquals(session, CloudSessionForPath(document.Path))) throw new IOException("The cloud connection changed.");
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
                if (!isTemporaryFileHome && string.Equals(activeGroupPath, cache, StringComparison.OrdinalIgnoreCase))
                    FileHomeTitleText.Text = locationName;
            }
            var icon = CreateCloudProviderIcon(provider.Icon);
            icon.Width = icon.Height = 18;
            root.Icon = icon;
            MenuFlyout menu = new();
            menu.Items.Add(MenuItem("Reconnect", "\uE8D7", async () => await RunCloudActionAsync(() => ConnectCloudStorageAsync(connection.Provider, connection))));
            if (connection.Provider == "googledrive")
                menu.Items.Add(MenuItem("Grant access to files…", "\uE8D7", async () => await RunCloudActionAsync(() => GrantGoogleDriveAccessAsync(connection))));
            if (connection.Provider == "onedrive" || CloudTrashWebDestination.ForConnection(connection) is not null)
                menu.Items.Add(MenuItem("Open cloud recycle bin", "\uE74D", async () => await RunCloudActionAsync(() => OpenCloudTrashAsync(connection))));
            menu.Items.Add(MenuItem("Disconnect", "\uE8BB", async () => await RunCloudActionAsync(() => DisconnectCloudAsync(connection)))); root.ContextFlyout = menu;
        }
        try
        {
            CloudWorkspaceSynchronizer sync = new(ProviderFor(connection), connection.RootId, cache, Path.Combine(CloudDataPath, connection.Id, "sync.json"), new AtomicFileDocumentStore(), documentSaveGate);
            cloudSyncSessions[connection.Id] = new(connection, sync);
            cloudTimer ??= CreateCloudTimer(); cloudTimer.Start();
            QueueCloudStatusRefresh();
        }
        catch (Exception exception) { unavailableLinkedFolders[cache] = exception.Message; RefreshLinkedFolderAvailability(); }
    }

    private DispatcherQueueTimer CreateCloudTimer()
    {
        var timer = DispatcherQueue.CreateTimer(); timer.Interval = TimeSpan.FromSeconds(5);
        timer.Tick += (_, _) => { foreach (var session in cloudSyncSessions.Values.ToArray()) if (session.Running.IsCompleted && session.NextAttempt <= DateTimeOffset.UtcNow) session.Running = SyncCloudSessionAsync(session); };
        return timer;
    }

    private async Task OpenCloudTrashAsync(CloudConnection connection)
    {
        Uri? address = connection.Provider == "onedrive"
            ? CloudTrashWebDestination.ForOneDrive(await ((OneDriveProvider)ProviderFor(connection)).GetWebUrlAsync(connection.RootId))
            : CloudTrashWebDestination.ForConnection(connection);
        if (address is null || !await Windows.System.Launcher.LaunchUriAsync(address))
            throw new IOException("The cloud recycle bin could not be opened.");
    }
    private async Task SyncCloudSessionAsync(CloudSyncSession session)
    {
        if (isDisposed || session.Cancellation.IsCancellationRequested) return;
        try
        {
            string? activePath = currentDocumentPath;
            long openIntentGeneration = documentOpenIntentGeneration;
            long openGeneration = documentOpenRequestGeneration;
            long navigationGeneration = linkedFolderNavigationGeneration;
            bool IsStillViewingDrawing() => !isDisposed && !session.Cancellation.IsCancellationRequested &&
                currentPage == MainPage.Canvas && currentCollaborationRoom is null &&
                openIntentGeneration == documentOpenIntentGeneration &&
                openGeneration == documentOpenRequestGeneration && navigationGeneration == linkedFolderNavigationGeneration &&
                string.Equals(activePath, currentDocumentPath, StringComparison.OrdinalIgnoreCase) &&
                activeFileOpenTransition is null && pendingDocumentLoad is null && !cloudConflictSheetOpen;

            if (activePath is not null && IsPathInside(activePath, session.Synchronizer.CacheRoot) && ViewModel.IsDirty && !await FlushCurrentDocumentAsync("cloudSync")) return;
            CloudSyncResult result = await session.Synchronizer.SyncAsync(new CloudProgress(update =>
            { if (session.State.Report(update)) QueueCloudStatusRefresh(); }), session.Cancellation.Token);
            if (isDisposed || session.Cancellation.IsCancellationRequested) return;
            session.PendingConflicts = await session.Synchronizer.ListConflictsAsync(session.Cancellation.Token);
            if (result.Conflicts.Count > 0) ViewModel.StatusText = $"{result.Conflicts.Count} cloud drawings need a version choice. Open a drawing to review it.";
            await RefreshCloudCacheIndexAsync(session, result);
            if (activePath is not null && IsPathInside(activePath, session.Synchronizer.CacheRoot) && IsStillViewingDrawing() &&
                documentTransitionGate.CurrentCount != 0 && File.Exists(activePath) && !ViewModel.IsDirty &&
                (await DocumentFileAccess.ReadAsync(activePath, session.Cancellation.Token)).Version != currentDocumentDiskVersion &&
                IsStillViewingDrawing() && !ViewModel.IsDirty)
                await OpenDocumentAsync(activePath, forceReload: true, backgroundCloudRefresh: true);
            unavailableLinkedFolders.Remove(session.Synchronizer.CacheRoot); RefreshLinkedFolderAvailability();
            session.Failures = 0; session.NextAttempt = DateTimeOffset.MinValue;
            session.State.Complete(result with { Conflicts = session.PendingConflicts.Select(item => item.RelativePath).ToArray() });
            if (activePath is not null && IsStillViewingDrawing() && !isInsertDialogOpen && exportDialog is null &&
                Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(RootGrid.XamlRoot).Count == 0)
            {
                var pending = session.PendingConflicts.FirstOrDefault(item => Path.GetFullPath(Path.Combine(session.Synchronizer.CacheRoot, item.RelativePath.Replace('/', Path.DirectorySeparatorChar))).Equals(activePath, StringComparison.OrdinalIgnoreCase));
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
            session.State.Fail(exception.Message, exception is HttpRequestException { StatusCode: null } && !HasInternetConnection());
            if (!isDisposed) { unavailableLinkedFolders[session.Synchronizer.CacheRoot] = exception.Message; RefreshLinkedFolderAvailability(); }
        }
        finally { QueueCloudStatusRefresh(); }
    }

    private async Task StopCloudConnectionAsync(string id)
    {
        if (!cloudSyncSessions.Remove(id, out var session)) return;
        session.Cancellation.Cancel(); await session.Running; session.Dispose();
        QueueCloudStatusRefresh();
    }
    private void RemoveCloudCredential(string id)
    {
        try { recoveryVault.Remove(recoveryVault.Retrieve("ExcalidrawZ.Cloud", id)); }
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
            ContentDialog confirm = new() { XamlRoot = RootGrid.XamlRoot, RequestedTheme = RootGrid.ActualTheme, Title = "Disconnect account?", Content = "This removes the account, its linked folders and local caches from ExcalidrawZ. Files stored in the cloud are not deleted.", PrimaryButtonText = "Disconnect", CloseButtonText = "Cancel" };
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
