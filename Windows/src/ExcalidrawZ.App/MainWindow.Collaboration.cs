using System.Text.Json;
using ExcalidrawZ.App.ViewModels;
using ExcalidrawZ.App.Views;
using ExcalidrawZ.Domain.Collaboration;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Storage.Documents;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private bool isCreatingCollaborationRoom;
    private ContentDialog? collaborationSourceDialog;
    private long collaborationLoadingGeneration;

    private bool IsCollaborationLoading => CollaborationLoadingLayer.Visibility == Visibility.Visible;

    private long ShowCollaborationLoading(CollaborationRoomItem room)
    {
        ++collaborationLoadingGeneration;
        CollaborationLoadingCover.Source = room.PreviewDocument?.CoverImage;
        CollaborationLoadingText.Text = $"Opening {room.Name}…";
        CollaborationLoadingRing.IsActive = true;
        CollaborationLoadingLayer.Visibility = Visibility.Visible;
        CanvasToolbar.Opacity = 0;
        CanvasToolbar.IsHitTestVisible = false;
        CanvasWebView.IsHitTestVisible = false;
        return collaborationLoadingGeneration;
    }

    private void HideCollaborationLoading(long? generation = null)
    {
        if (!IsCollaborationLoading || generation is { } expected && expected != collaborationLoadingGeneration) return;
        ++collaborationLoadingGeneration;
        CollaborationLoadingRing.IsActive = false;
        CollaborationLoadingLayer.Visibility = Visibility.Collapsed;
        CollaborationLoadingCover.Source = null;
        CanvasWebView.Opacity = 1;
        CanvasWebView.IsHitTestVisible = activeFileOpenTransition is null;
        if (activeFileOpenTransition is null)
        {
            CanvasToolbar.Opacity = 1;
            CanvasToolbar.IsHitTestVisible = ViewModel.IsCanvasReady;
        }
    }

    private static readonly JsonSerializerOptions CollaborationRoomJsonOptions = new()
    {
        WriteIndented = true,
    };

    private async void CreateRoomButton_Click(object sender, RoutedEventArgs e)
    {
        if (isCreatingCollaborationRoom || isDisposed) return;
        isCreatingCollaborationRoom = true;
        try
        {
            if (!await RequireRoomRegistrationAccessAsync()) return;
            await ShowCreateCollaborationRoomAsync();
        }
        catch (Exception exception)
        {
            if (isDisposed) return;
            CollaborationStatusBar.Title = "Couldn’t create the room";
            CollaborationStatusBar.Message = exception.Message;
            CollaborationStatusBar.Severity = InfoBarSeverity.Error;
            CollaborationStatusBar.IsOpen = true;
        }
        finally
        {
            isCreatingCollaborationRoom = false;
        }
    }

    private async Task ShowCreateCollaborationRoomAsync()
    {
        if (RootGrid.XamlRoot is not { } xamlRoot)
        {
            return;
        }

        CreateCollaborationRoomChoiceView choices = new();
        ContentDialog creationKindDialog = new()
        {
            XamlRoot = xamlRoot,
            RequestedTheme = RootGrid.ActualTheme,
            Content = choices,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        creationKindDialog.Resources["ContentDialogMinWidth"] = 280d;
        creationKindDialog.Resources["ContentDialogMaxWidth"] = 504d;
        void UpdateChoiceWidth() => choices.Width = Math.Max(232, Math.Min(456, xamlRoot.Size.Width - 112));
        void RootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => UpdateChoiceWidth();
        UpdateChoiceWidth();
        choices.CloseRequested += (_, _) => creationKindDialog.Hide();
        creationKindDialog.Opened += (_, _) => choices.FocusFirstChoice();
        xamlRoot.Changed += RootChanged;
        try
        {
            await creationKindDialog.ShowAsync();
        }
        finally
        {
            xamlRoot.Changed -= RootChanged;
        }

        if (choices.StartFromFile is not { } startFromFile)
        {
            return;
        }

        if (isDisposed) return;
        string username = CollaborationNameTextBox.Text.Trim();
        if (startFromFile)
        {
            await ShowCollaborationSourceBrowserAsync(username);
            return;
        }

        CreateCollaborationRoomDialogContent content = new()
        {
            RoomName = string.IsNullOrWhiteSpace(username) ? "Untitled" : $"{username}'s Room",
        };
        ContentDialog dialog = new()
        {
            XamlRoot = RootGrid.XamlRoot,
            Title = "Create collaboration room",
            Content = content,
            PrimaryButtonText = "Create",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(content.RoomName),
        };
        content.InputChanged += (_, _) =>
            dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(content.RoomName);
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        if (!isDisposed) await CreateAndEnterCollaborationRoomAsync(content.RoomName, null, username);
    }

    private async Task CreateAndEnterCollaborationRoomAsync(string name, string? sourceDocumentPath, string username)
    {
        if (isDisposed || !await RequireRoomRegistrationAccessAsync()) return;
        CollaborationRoomLink link = CollaborationRoomLink.Create(name);
        string localDocumentPath = await CreateCollaborationDocumentAsync(sourceDocumentPath);
        if (isDisposed) return;
        CollaborationRoomItem room = new(
            name,
            link.RoomId,
            link.InvitationUrl,
            IsOwner: true,
            DateTimeOffset.UtcNow,
            localDocumentPath);
        if (!await AddAndEnterRoomAsync(room, username, seedLocalDocument: sourceDocumentPath is not null))
            File.Delete(localDocumentPath);
    }

    private async void JoinRoomButton_Click(object sender, RoutedEventArgs e)
    {
        if (isDisposed || !await RequireRoomRegistrationAccessAsync()) return;
        JoinCollaborationRoomDialogContent content = new();
        ContentDialog dialog = new()
        {
            XamlRoot = RootGrid.XamlRoot,
            Title = "Join collaboration room",
            Content = content,
            PrimaryButtonText = "Join",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = false,
        };
        content.ValidationChanged += (_, _) => dialog.IsPrimaryButtonEnabled = content.CanJoin;
        if (await dialog.ShowAsync() != ContentDialogResult.Primary ||
            !content.TryGetRoom(out CollaborationRoomLink? link) ||
            link is null)
        {
            return;
        }

        CollaborationRoomItem room = new(
            content.RoomName,
            link.RoomId,
            link.InvitationUrl,
            IsOwner: false,
            DateTimeOffset.UtcNow);
        await AddAndEnterRoomAsync(room, CollaborationNameTextBox.Text.Trim());
    }

    private async void CollaborationRoomItemView_Invoked(object? sender, EventArgs e)
    {
        if (sender is FileHomeItemView { DataContext: CollaborationRoomItem room })
        {
            await EnterCollaborationRoomAsync(room, CollaborationNameTextBox.Text.Trim());
        }
    }

    private async Task<bool> AddAndEnterRoomAsync(CollaborationRoomItem room, string username, bool seedLocalDocument = false)
    {
        // Recheck admission at the mutation boundary, including callbacks from
        // the source browser and joins that were already open when the list changed.
        await collaborationRoomAdmissionGate.WaitAsync();
        try
        {
            if (isDisposed || !await RequireRoomRegistrationAccessAsync(room.RoomId)) return false;
            InitializeCollaborationPreview(room);
            CollaborationRoomItem? existing = ViewModel.CollaborationRooms.FirstOrDefault(
                item => string.Equals(item.RoomId, room.RoomId, StringComparison.Ordinal));
            if (existing is not null)
            {
                ViewModel.CollaborationRooms.Remove(existing);
                room = existing;
            }
            ViewModel.CollaborationRooms.Insert(0, room);
            UpdateCollaborationEmptyState();
            await SaveCollaborationRoomsAsync();
        }
        finally { collaborationRoomAdmissionGate.Release(); }
        await EnterCollaborationRoomAsync(room, username, seedLocalDocument);
        return true;
    }

    private async Task EnterCollaborationRoomAsync(CollaborationRoomItem room, string username, bool seedLocalDocument = false)
    {
        if (isDisposed) return;
        if (!localCanvasSession.IsReady && collaborationSessions.Count == 0)
        {
            CollaborationStatusBar.Title = "Canvas is still starting";
            CollaborationStatusBar.Message = "Try entering the room again when the canvas is ready.";
            CollaborationStatusBar.Severity = InfoBarSeverity.Warning;
            CollaborationStatusBar.IsOpen = true;
            return;
        }

        ++documentOpenRequestGeneration;
        await documentTransitionGate.WaitAsync();
        CanvasSession? session = null;
        long? loadingGeneration = null;
        MainPage previousPage = currentPage;
        try
        {
            if (isDisposed) return;
            if (!await RequireRoomConnectionAccessAsync(room.RoomId)) return;
            bool canReuse = collaborationSessions.TryGetValue(room.RoomId, out session) &&
                session.IsReady && !session.IsFaulted;
            if (!canReuse)
            {
                loadingGeneration = ShowCollaborationLoading(room);
                ShowPage(MainPage.Canvas);
            }
            if (!activeCanvasSession.IsFaulted && !await FlushCurrentDocumentAsync("enterCollaboration"))
            {
                HideCollaborationLoading(loadingGeneration);
                ShowPage(previousPage);
                return;
            }
            InvalidateCurrentDocumentCoverIfNeeded();
            CancelFileOpenTransition(activeFileOpenTransition);
            startupDocumentPath = null;
            if (!canReuse)
            {
                if (session is not null)
                {
                    collaborationSessions.Remove(room.RoomId);
                    DisposeCanvasSession(session);
                }
                WebView2 view = new() { Opacity = 0, IsHitTestVisible = false, IsTabStop = false };
                CanvasWebViews.Children.Add(view);
                session = CreateCanvasSession(view, room);
                collaborationSessions.Add(room.RoomId, session);
            }
            ActivateCanvasSession(session!);
            ShowPage(MainPage.Canvas);
            CollaborationStatusBar.IsOpen = false;
            if (canReuse)
            {
                // Reuse the live document, connection, viewport and undo history.
                session!.Host.UpdateCollaborationUsername(username);
                ViewModel.StatusText = room.Name;
                CanvasToolbar.Opacity = 1;
                CanvasToolbar.IsHitTestVisible = true;
                session.View.Focus(FocusState.Programmatic);
                return;
            }

            ViewModel.StatusText = $"Joining {room.Name}…";
            await session!.Host.InitializeRoomAsync(Path.Combine(AppContext.BaseDirectory, "CanvasContent"), room.RoomId, username);
            if (isDisposed) return;
            // Seed a copied drawing only for its initial creation, never on reconnect/reentry.
            if (seedLocalDocument && room.LocalDocumentPath is { Length: > 0 } path && File.Exists(path))
            {
                DocumentFileContent content = await DocumentFileAccess.ReadAsync(path);
                ExcalidrawDocument document = ExcalidrawDocument.Parse(
                    System.Text.Encoding.UTF8.GetString(content.Content).TrimStart('\uFEFF'));
                await LoadDocumentIntoCanvasAsync(path, document);
                session.DocumentPath = path;
                session.DocumentBase = document;
                session.DiskVersion = content.Version;
            }
            ActivateCanvasSession(session);
            RefreshCanvasDrawingSettingsFromDocument();
            MarkCollaborationPreviewDirty(session);
            HideCollaborationLoading(loadingGeneration);
            ViewModel.StatusText = room.Name;
            if (currentPage == MainPage.Canvas) session.View.Focus(FocusState.Programmatic);
            QueueMissingFileCovers();
        }
        catch (OperationCanceledException) when (isDisposed) { }
        catch (Exception exception)
        {
            if (isDisposed) return;
            HideCollaborationLoading(loadingGeneration);
            if (session is not null && collaborationSessions.GetValueOrDefault(room.RoomId) == session)
            {
                collaborationSessions.Remove(room.RoomId);
                if (ReferenceEquals(activeCanvasSession, session)) ActivateCanvasSession(localCanvasSession);
                DisposeCanvasSession(session);
            }
            if (currentPage == MainPage.Canvas) ShowPage(MainPage.Collaboration);
            CollaborationStatusBar.Title = "Couldn’t enter the room";
            CollaborationStatusBar.Message = exception.Message;
            CollaborationStatusBar.Severity = InfoBarSeverity.Error;
            CollaborationStatusBar.IsOpen = true;
        }
        finally
        {
            documentTransitionGate.Release();
        }
    }

    private async Task DisconnectCollaborationRoomAsync(CollaborationRoomItem room)
    {
        await documentTransitionGate.WaitAsync();
        try
        {
            if (!collaborationSessions.TryGetValue(room.RoomId, out CanvasSession? session)) return;
            if (!session.IsFaulted)
            {
                if (!await SaveCanvasDocumentAsync(session, "disconnectRoom")) return;
                await CacheCollaborationPreviewAsync(session);
            }
            collaborationSessions.Remove(room.RoomId);
            if (ReferenceEquals(activeCanvasSession, session))
            {
                HideCollaborationLoading();
                ActivateCanvasSession(localCanvasSession);
                if (currentPage == MainPage.Canvas) ShowPage(MainPage.Collaboration);
            }
            DisposeCanvasSession(session);
        }
        finally { documentTransitionGate.Release(); }
    }

    private async Task ShowCollaborationSourceBrowserAsync(string username)
    {
        if (RootGrid.XamlRoot is not { } xamlRoot || isDisposed) return;
        IReadOnlyList<DrawingBrowserEntry> libraryEntries = await DrawingFileBrowser.ReadFolderAsync(libraryRootPath);
        if (isDisposed) return;
        DrawingBrowserLocation[] groups = libraryEntries.Where(entry => entry.IsDirectory)
            .OrderBy(entry => !string.Equals(entry.Path, defaultGroupPath, StringComparison.OrdinalIgnoreCase))
            .Select(entry => new DrawingBrowserLocation(GetGroupDisplayName(entry.Path), entry.Path)).ToArray();
        DrawingBrowserLocation[] localFolders = LinkedStorageHeader.MenuItems.OfType<NavigationViewItem>()
            .Select(item => item.DataContext).OfType<SidebarLinkedFolderItem>()
            .Select(folder => new DrawingBrowserLocation(folder.DisplayName, folder.Path)).ToArray();
        using DrawingFileBrowserView content = new(groups, localFolders, async selection =>
        {
            if (isDisposed) throw new OperationCanceledException();
            await CreateAndEnterCollaborationRoomAsync(selection.Name, selection.Path, username);
        });
        ContentDialog dialog = new()
        {
            XamlRoot = xamlRoot,
            RequestedTheme = RootGrid.ActualTheme,
            Content = content,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
        };
        dialog.Resources["ContentDialogMinWidth"] = 280d;
        dialog.Resources["ContentDialogMaxWidth"] = 880d;
        void UpdateLayout()
        {
            content.Width = Math.Max(232, Math.Min(832, xamlRoot.Size.Width - 112));
            content.Height = Math.Max(240, Math.Min(520, xamlRoot.Size.Height - 128));
        }
        void RootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => UpdateLayout();
        UpdateLayout();
        content.CloseRequested += (_, _) => DispatcherQueue.TryEnqueue(() => dialog.Hide());
        dialog.Closing += (_, args) => { if (content.IsCreating && !isDisposed) args.Cancel = true; };
        dialog.Opened += async (_, _) => await content.InitializeAsync(defaultGroupPath);
        xamlRoot.Changed += RootChanged;
        collaborationSourceDialog = dialog;
        try { await dialog.ShowAsync(); }
        finally
        {
            xamlRoot.Changed -= RootChanged;
            collaborationSourceDialog = null;
        }
        if (pendingSubscriptionUpgradeReason is { } reason)
        {
            pendingSubscriptionUpgradeReason = null;
            await ShowSubscriptionUpgradeAsync(reason);
        }
    }

    private async Task<string> CreateCollaborationDocumentAsync(string? sourcePath)
    {
        string directory = Path.Combine(
            Path.GetDirectoryName(collaborationRoomsPath) ??
                throw new InvalidOperationException("The collaboration folder is unavailable."),
            "documents");
        Directory.CreateDirectory(directory);
        string destination = Path.Combine(directory, $"{Guid.NewGuid():N}.excalidraw");
        byte[] content;
        if (sourcePath is null)
        {
            content = System.Text.Encoding.UTF8.GetBytes(
                ExcalidrawDocument.CreateEmpty().ToJson(writeIndented: true));
        }
        else
        {
            content = (await ReadProtectedDrawingAsync(sourcePath)).Content;
            _ = ExcalidrawDocument.Parse(System.Text.Encoding.UTF8
                .GetString(content)
                .TrimStart('\uFEFF'));
        }
        await documentStore.WriteAsync(destination, content);
        return destination;
    }

    private void LoadCollaborationRooms()
    {
        try
        {
            if (File.Exists(collaborationRoomsPath))
            {
                IReadOnlyList<CollaborationRoomItem>? rooms = JsonSerializer.Deserialize<List<CollaborationRoomItem>>(
                    File.ReadAllText(collaborationRoomsPath));
                foreach (CollaborationRoomItem room in rooms ?? [])
                {
                    if (CollaborationRoomLink.IsValidRoomId(room.RoomId))
                    {
                        InitializeCollaborationPreview(room);
                        ViewModel.CollaborationRooms.Add(room);
                    }
                }
            }
        }
        catch (JsonException)
        {
            ViewModel.StatusText = "The saved collaboration room list could not be read.";
        }
        UpdateCollaborationEmptyState();
    }

    private void LoadCollaborationProfile()
    {
        try
        {
            if (File.Exists(collaborationProfilePath))
            {
                CollaborationNameTextBox.Text = File.ReadAllText(collaborationProfilePath).Trim();
            }
        }
        catch (IOException)
        {
            ViewModel.StatusText = "The collaboration profile could not be read.";
        }
        finally
        {
            UpdateCollaborationActionsState();
        }
    }

    private void UpdateCollaborationActionsState()
    {
        bool hasDisplayName = !string.IsNullOrWhiteSpace(CollaborationNameTextBox.Text);
        CreateRoomButton.IsEnabled = hasDisplayName;
        JoinRoomButton.IsEnabled = hasDisplayName;
        CollaborationRoomsList.IsEnabled = hasDisplayName;
    }

    private void SaveCollaborationProfile()
    {
        try
        {
            string? directory = Path.GetDirectoryName(collaborationProfilePath);
            if (directory is null)
            {
                return;
            }
            Directory.CreateDirectory(directory);
            File.WriteAllText(collaborationProfilePath, CollaborationNameTextBox.Text.Trim());
        }
        catch (IOException)
        {
            ViewModel.StatusText = "The collaboration profile could not be saved.";
        }
    }

    private async Task SaveCollaborationRoomsAsync()
    {
        string? directory = Path.GetDirectoryName(collaborationRoomsPath);
        if (directory is null)
        {
            return;
        }
        Directory.CreateDirectory(directory);
        string temporaryPath = $"{collaborationRoomsPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            string json = JsonSerializer.Serialize(
                ViewModel.CollaborationRooms,
                CollaborationRoomJsonOptions);
            await File.WriteAllTextAsync(temporaryPath, json);
            File.Move(temporaryPath, collaborationRoomsPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private void UpdateCollaborationEmptyState()
    {
        bool hasRooms = ViewModel.CollaborationRooms.Count > 0;
        CollaborationRoomsSection.Visibility = hasRooms
            ? Visibility.Visible
            : Visibility.Collapsed;
        CollaborationContentPanel.VerticalAlignment = hasRooms
            ? VerticalAlignment.Top
            : VerticalAlignment.Center;
        CollaborationActionsPanel.Orientation = hasRooms
            ? Orientation.Horizontal
            : Orientation.Vertical;
    }

    private MenuFlyout CreateCollaborationRoomContextFlyout(CollaborationRoomItem room)
    {
        MenuFlyout flyout = new();
        flyout.Items.Add(MenuItem("Open", "\uE8A7", async () =>
            await EnterCollaborationRoomAsync(room, CollaborationNameTextBox.Text.Trim())));
        flyout.Items.Add(MenuItem("Copy invitation link", "\uE71B", () =>
        {
            DataPackage package = new();
            package.SetText(new CollaborationRoomLink(room.RoomId, room.Name).AppInvitationUrl);
            Clipboard.SetContent(package);
            ViewModel.StatusText = "Invitation link copied";
        }));
        MenuFlyoutItem disconnect = MenuItem("Disconnect", "\uE8BB", async () => await DisconnectCollaborationRoomAsync(room));
        disconnect.IsEnabled = collaborationSessions.ContainsKey(room.RoomId);
        flyout.Items.Add(disconnect);
        flyout.Items.Add(new MenuFlyoutSeparator());
        flyout.Items.Add(MenuItem("Remove from list", "\uE74D", async () =>
        {
            await DisconnectCollaborationRoomAsync(room);
            if (collaborationSessions.ContainsKey(room.RoomId)) return;
            ViewModel.CollaborationRooms.Remove(room);
            UpdateCollaborationEmptyState();
            await SaveCollaborationRoomsAsync();
        }));
        return flyout;
    }

    private void CollaborationRoomItemView_ContextMenuRequested(object? sender, EventArgs args)
    {
        if (sender is FileHomeItemView { DataContext: CollaborationRoomItem room } item)
        {
            CreateCollaborationRoomContextFlyout(room).ShowAt(item);
        }
    }
}
