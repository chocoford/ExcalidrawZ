using System.Collections.ObjectModel;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using ExcalidrawZ.Canvas.Synchronization;
using ExcalidrawZ.Domain.Documents;
using Microsoft.UI.Xaml.Media;

namespace ExcalidrawZ.App.ViewModels;

public sealed class MainWindowViewModel : ObservableObject
{
    private string documentName = "No document";
    private string statusText = "Starting WebView2…";
    private bool isCanvasReady;
    private bool isDirty;
    private readonly DocumentSearchResults<SidebarDocumentItem> homeSearch;

    public MainWindowViewModel()
    {
        homeSearch = new(RecentDocuments, document => document.DisplayName, document => document.Path);
    }

    public string DocumentName
    {
        get => documentName;
        set
        {
            if (SetProperty(ref documentName, value))
            {
                OnPropertyChanged(nameof(WindowTitle));
            }
        }
    }

    public string StatusText
    {
        get => statusText;
        set => SetProperty(ref statusText, value);
    }

    public bool IsCanvasReady
    {
        get => isCanvasReady;
        set => SetProperty(ref isCanvasReady, value);
    }

    public bool IsDirty
    {
        get => isDirty;
        set
        {
            if (SetProperty(ref isDirty, value))
            {
                OnPropertyChanged(nameof(WindowTitle));
            }
        }
    }

    public string WindowTitle => IsDirty
        ? $"{DocumentName} * — ExcalidrawZ"
        : $"{DocumentName} — ExcalidrawZ";

    public ObservableCollection<SidebarDocumentItem> RecentDocuments { get; } = [];

    public ObservableCollection<SidebarDocumentItem> HomeSearchResults => homeSearch.Items;

    public ObservableCollection<SidebarDocumentItem> GroupDocuments { get; } = [];

    public ObservableCollection<CollaborationRoomItem> CollaborationRooms { get; } = [];

    public void AddOrPromoteRecentDocument(string path, string? displayLocation = null)
    {
        SidebarDocumentItem? existing = RecentDocuments.FirstOrDefault(
            item => string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            if (!string.IsNullOrWhiteSpace(displayLocation))
            {
                existing.SetDisplayLocation(displayLocation);
            }
            int index = RecentDocuments.IndexOf(existing);
            if (index > 0) RecentDocuments.Move(index, 0);
            return;
        }

        RecentDocuments.Insert(0, SidebarDocumentItem.FromPath(path, displayLocation));
    }

    public void SearchDocuments(string? query) => homeSearch.UpdateQuery(query);

    public void SetGroupDocuments(IEnumerable<SidebarDocumentItem> documents)
    {
        GroupDocuments.Clear();
        foreach (SidebarDocumentItem document in documents)
        {
            GroupDocuments.Add(document);
        }
    }

    public void RemoveRecentDocument(string path)
    {
        SidebarDocumentItem? document = RecentDocuments.FirstOrDefault(
            item => string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase));
        if (document is not null)
        {
            RecentDocuments.Remove(document);
        }
    }

    public void RemoveRecentDocumentsUnder(string directoryPath)
    {
        string directory = System.IO.Path.GetFullPath(directoryPath)
            .TrimEnd(System.IO.Path.DirectorySeparatorChar) + System.IO.Path.DirectorySeparatorChar;
        foreach (SidebarDocumentItem document in RecentDocuments
            .Where(item => System.IO.Path.GetFullPath(item.Path)
                .StartsWith(directory, StringComparison.OrdinalIgnoreCase))
            .ToList())
        {
            RecentDocuments.Remove(document);
        }
    }
}

public sealed record CollaborationRoomItem(
    string Name,
    string RoomId,
    string InvitationUrl,
    bool IsOwner,
    DateTimeOffset UpdatedAt,
    string? LocalDocumentPath = null)
{
    public string RoleText => IsOwner ? "Owner" : "Joined";

    [JsonIgnore]
    public SidebarDocumentItem? PreviewDocument { get; set; }
}

public sealed class SidebarDocumentItem : ObservableObject
{
    private readonly DocumentCoverCache<ImageSource> coverCache = new();
    private string displayLocation;
    private string modifiedText;

    private SidebarDocumentItem(
        string displayName,
        string path,
        string displayLocation,
        string modifiedText)
    {
        DisplayName = displayName;
        Path = path;
        this.displayLocation = displayLocation;
        this.modifiedText = modifiedText;
    }

    public string DisplayName { get; }

    public string Path { get; }

    public string DisplayLocation
    {
        get => displayLocation;
        private set => SetProperty(ref displayLocation, value);
    }

    public string ModifiedText
    {
        get => modifiedText;
        private set => SetProperty(ref modifiedText, value);
    }

    public ImageSource? CoverImage => coverCache.Image;

    public string? CoverTheme => coverCache.Theme;

    public long CoverRevision => coverCache.Revision;

    public static SidebarDocumentItem FromPath(string path, string? displayLocation = null, DateTime? modifiedAt = null,
        string? displayName = null)
    {
        DateTime modified = modifiedAt?.ToLocalTime() ?? File.GetLastWriteTime(path);
        string modifiedText = modified == default
            ? "Local drawing"
            : $"Modified {modified:g}";
        string? fallbackLocation = System.IO.Path.GetFileName(
            System.IO.Path.GetDirectoryName(path));
        return new SidebarDocumentItem(
            displayName ?? System.IO.Path.GetFileNameWithoutExtension(path),
            path,
            !string.IsNullOrWhiteSpace(displayLocation)
                ? displayLocation
                : string.IsNullOrWhiteSpace(fallbackLocation) ? "/" : fallbackLocation,
            modifiedText);
    }

    public void SetDisplayLocation(string value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            DisplayLocation = value;
        }
    }

    public bool TrySetCover(ImageSource image, string theme, long revision)
    {
        if (!coverCache.TryUpdate(image, theme, revision)) return false;
        OnPropertyChanged(nameof(CoverImage));
        return true;
    }

    public void RefreshAfterSave(bool invalidateCover = true)
    {
        DateTime modified = File.GetLastWriteTime(Path);
        ModifiedText = modified == default
            ? "Local drawing"
            : $"Modified {modified:g}";
        if (invalidateCover)
        {
            coverCache.Invalidate();
        }
    }

    public override string ToString() => DisplayName;
}
