using System.Text.Json;
using ExcalidrawZ.App.ViewModels;
using ExcalidrawZ.App.Views;
using ExcalidrawZ.Domain.Collaboration;
using ExcalidrawZ.Domain.Documents;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private static readonly JsonSerializerOptions CollaborationRoomJsonOptions = new()
    {
        WriteIndented = true,
    };

    private async void CreateRoomButton_Click(object sender, RoutedEventArgs e)
    {
        ContentDialog creationKindDialog = new()
        {
            XamlRoot = RootGrid.XamlRoot,
            Title = "Create a new room",
            Content = "Start with a blank canvas or copy an existing drawing into the new room.",
            PrimaryButtonText = "Blank room",
            SecondaryButtonText = "From file",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        ContentDialogResult creationKind = await creationKindDialog.ShowAsync();
        if (creationKind == ContentDialogResult.None)
        {
            return;
        }

        string? sourceDocumentPath = creationKind == ContentDialogResult.Secondary
            ? await PickCollaborationSourceFileAsync()
            : null;
        if (creationKind == ContentDialogResult.Secondary && sourceDocumentPath is null)
        {
            return;
        }

        string username = CollaborationNameTextBox.Text.Trim();
        CreateCollaborationRoomDialogContent content = new()
        {
            RoomName = sourceDocumentPath is not null
                ? Path.GetFileNameWithoutExtension(sourceDocumentPath)
                : string.IsNullOrWhiteSpace(username) ? "Untitled" : $"{username}'s Room",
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

        CollaborationRoomLink link = CollaborationRoomLink.Create(content.RoomName);
        string localDocumentPath = await CreateCollaborationDocumentAsync(sourceDocumentPath);
        CollaborationRoomItem room = new(
            content.RoomName,
            link.RoomId,
            link.InvitationUrl,
            IsOwner: true,
            DateTimeOffset.UtcNow,
            localDocumentPath);
        await AddAndEnterRoomAsync(room, username);
    }

    private async void JoinRoomButton_Click(object sender, RoutedEventArgs e)
    {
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

    private async void CollaborationRoomButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: CollaborationRoomItem room })
        {
            await EnterCollaborationRoomAsync(room, CollaborationNameTextBox.Text.Trim());
        }
    }

    private async Task AddAndEnterRoomAsync(CollaborationRoomItem room, string username)
    {
        CollaborationRoomItem? existing = ViewModel.CollaborationRooms.FirstOrDefault(
            item => string.Equals(item.RoomId, room.RoomId, StringComparison.Ordinal));
        if (existing is not null)
        {
            ViewModel.CollaborationRooms.Remove(existing);
        }
        ViewModel.CollaborationRooms.Insert(0, room);
        UpdateCollaborationEmptyState();
        await SaveCollaborationRoomsAsync();
        await EnterCollaborationRoomAsync(room, username);
    }

    private async Task EnterCollaborationRoomAsync(CollaborationRoomItem room, string username)
    {
        if (canvasHost is null || !ViewModel.IsCanvasReady)
        {
            CollaborationStatusBar.Title = "Canvas is still starting";
            CollaborationStatusBar.Message = "Try entering the room again when the canvas is ready.";
            CollaborationStatusBar.Severity = InfoBarSeverity.Warning;
            CollaborationStatusBar.IsOpen = true;
            return;
        }

        if (!await FlushCurrentDocumentAsync("enterCollaboration"))
        {
            return;
        }
        InvalidateCurrentDocumentCoverIfNeeded();
        ResetCurrentDocumentState();
        currentCollaborationRoom = room;
        if (room.LocalDocumentPath is { Length: > 0 } localDocumentPath && File.Exists(localDocumentPath))
        {
            startupDocumentPath = localDocumentPath;
        }
        ViewModel.DocumentName = room.Name;
        ViewModel.StatusText = $"Joining {room.Name}…";
        ViewModel.IsCanvasReady = false;
        CanvasWebView.Opacity = 0;
        ShowPage(MainPage.Canvas);

        try
        {
            await canvasHost.NavigateToRoomAsync(room.RoomId, username);
        }
        catch (Exception exception)
        {
            currentCollaborationRoom = null;
            CanvasWebView.Opacity = 1;
            ViewModel.IsCanvasReady = true;
            ShowPage(MainPage.Collaboration);
            CollaborationStatusBar.Title = "Couldn’t enter the room";
            CollaborationStatusBar.Message = exception.Message;
            CollaborationStatusBar.Severity = InfoBarSeverity.Error;
            CollaborationStatusBar.IsOpen = true;
        }
    }

    private async Task<string?> PickCollaborationSourceFileAsync()
    {
        FileOpenPicker picker = new()
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            ViewMode = PickerViewMode.List,
        };
        picker.FileTypeFilter.Add(".excalidraw");
        picker.FileTypeFilter.Add(".json");
        nint windowHandle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, windowHandle);
        StorageFile? file = await picker.PickSingleFileAsync();
        return file?.Path;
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
            content = await File.ReadAllBytesAsync(sourcePath);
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
            package.SetText(room.InvitationUrl);
            Clipboard.SetContent(package);
            ViewModel.StatusText = "Invitation link copied";
        }));
        flyout.Items.Add(new MenuFlyoutSeparator());
        flyout.Items.Add(MenuItem("Remove from list", "\uE74D", async () =>
        {
            ViewModel.CollaborationRooms.Remove(room);
            UpdateCollaborationEmptyState();
            await SaveCollaborationRoomsAsync();
        }));
        return flyout;
    }

    private void CollaborationRoom_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        if (sender is Button { Tag: CollaborationRoomItem room } button)
        {
            args.Handled = true;
            CreateCollaborationRoomContextFlyout(room).ShowAt(button);
        }
    }
}
