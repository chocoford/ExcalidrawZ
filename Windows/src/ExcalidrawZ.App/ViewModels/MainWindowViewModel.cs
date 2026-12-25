using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using ExcalidrawZ.Canvas.Synchronization;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Storage.Cloud;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace ExcalidrawZ.App.ViewModels;

public sealed class MainWindowViewModel : ObservableObject
{
    private string documentName = AppText.Get("NoDocument");
    private string statusText = AppText.Get("StartingWebView_419f202");
    private bool isCanvasReady;
    private bool isDirty;
    private readonly DocumentSearchResults<SidebarDocumentItem> homeSearch;
    private readonly DocumentSearchResults<SidebarDocumentItem> visibleRecents;

    public MainWindowViewModel()
    {
        homeSearch = new(RecentDocuments, document => document.DisplayName, document => document.Path);
        visibleRecents = new(RecentDocuments, document => document.DisplayName, document => document.Path);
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
        ? $"{DocumentName} * — {AppProfile.DisplayName}"
        : $"{DocumentName} — {AppProfile.DisplayName}";

    public ObservableCollection<SidebarDocumentItem> RecentDocuments { get; } = [];

    public ObservableCollection<SidebarDocumentItem> HomeSearchResults => homeSearch.Items;
    public ObservableCollection<SidebarDocumentItem> VisibleRecentDocuments => visibleRecents.Items;

    public void SetDocumentVisibility(Func<SidebarDocumentItem, bool> predicate)
    {
        homeSearch.SetFilter(predicate);
        visibleRecents.SetFilter(predicate);
    }

    public ObservableCollection<SidebarDocumentItem> GroupDocuments { get; } = [];
    public ObservableCollection<HomeFolderItem> GroupFolders { get; } = [];

    public ObservableCollection<CollaborationRoomItem> CollaborationRooms { get; } = [];

    public void AddOrPromoteRecentDocument(string path, string? displayLocation = null, Guid? libraryId = null, string? displayName = null)
    {
        SidebarDocumentItem? existing = RecentDocuments.FirstOrDefault(
            item => libraryId is not null && item.LibraryId == libraryId || string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            existing.UpdateLibraryLocation(path, displayName ?? System.IO.Path.GetFileNameWithoutExtension(path), libraryId);
            if (!string.IsNullOrWhiteSpace(displayLocation))
            {
                existing.SetDisplayLocation(displayLocation);
            }
            int index = RecentDocuments.IndexOf(existing);
            if (index > 0) RecentDocuments.Move(index, 0);
            else { homeSearch.UpdateQuery(homeSearch.Query); visibleRecents.UpdateQuery(null); }
            return;
        }

        var created = SidebarDocumentItem.FromPath(path, displayLocation, displayName: displayName);
        created.UpdateLibraryLocation(path, created.DisplayName, libraryId);
        RecentDocuments.Insert(0, created);
    }

    public void SearchDocuments(string? query) => homeSearch.UpdateQuery(query);

    public void SetGroupDocuments(IEnumerable<SidebarDocumentItem> documents)
    {
        SidebarDocumentItem[] next = documents.ToArray();
        if (GroupDocuments.SequenceEqual(next)) return;
        GroupDocuments.Clear();
        foreach (SidebarDocumentItem document in next)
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

public enum CollaborationRoomStatus { None, Idle, Loading, Ready, Failed }

public sealed record CollaborationRoomItem(
    string Name,
    string RoomId,
    string InvitationUrl,
    bool IsOwner,
    DateTimeOffset UpdatedAt,
    string? LocalDocumentPath = null) : INotifyPropertyChanged
{
    private CollaborationRoomStatus status = CollaborationRoomStatus.Idle;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string RoleText => AppText.Get(IsOwner ? "CollaborationRoomOwner" : "CollaborationRoomJoined");

    [JsonIgnore]
    public CollaborationRoomStatus Status
    {
        get => status;
        set
        {
            if (status == value) return;
            status = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Status)));
        }
    }

    [JsonIgnore]
    public SidebarDocumentItem? PreviewDocument { get; set; }
}

public enum FileCoverAccess { Plaintext, Locked, TemporarilyUnlocked }

public sealed class SidebarDocumentItem : ObservableObject
{
    private readonly DocumentCoverCache<ImageSource> coverCache = new();
    private FileCoverAccess coverAccess;
    private long lockedCoverRevision = -1;
    private string displayLocation;
    private string modifiedText;
    private DateTime modifiedAtUtc;
    private bool isCloudPlaceholder;
    private CloudSyncProgress? cloudStatus;
    private string displayName;
    private string path;

    private SidebarDocumentItem(
        string displayName,
        string path,
        string displayLocation,
        DateTime modifiedAtUtc)
    {
        this.displayName = displayName;
        this.path = path;
        this.displayLocation = displayLocation;
        this.modifiedAtUtc = modifiedAtUtc;
        modifiedText = FormatModifiedTime(modifiedAtUtc);
    }

    public string DisplayName { get => displayName; private set => SetProperty(ref displayName, value); }

    public string Path { get => path; private set => SetProperty(ref path, value); }
    public Guid? LibraryId { get; private set; }
    public void UpdateLibraryLocation(string newPath, string name, Guid? id)
    { LibraryId = id; Path = newPath; DisplayName = name; }
    public CloudSyncProgress? CloudStatus { get => cloudStatus; set => SetProperty(ref cloudStatus, value); }
    public bool IsCloudPlaceholder
    {
        get => isCloudPlaceholder;
        private set { if (SetProperty(ref isCloudPlaceholder, value)) OnPropertyChanged(nameof(ModifiedText)); }
    }
    public DateTime ModifiedAtUtc => modifiedAtUtc;

    public string DisplayLocation
    {
        get => displayLocation;
        private set => SetProperty(ref displayLocation, value);
    }

    public string ModifiedText
    {
        get => IsCloudPlaceholder && modifiedAtUtc == DateTime.MinValue ? AppText.Get("CloudStorage_9644abb") : modifiedText;
        private set => SetProperty(ref modifiedText, value);
    }

    public FileCoverAccess CoverAccess => coverAccess;
    public ImageSource? CoverImage => coverAccess == FileCoverAccess.Locked ? null : coverCache.Image;
    public Visibility FilePlaceholderVisibility => CoverAccess == FileCoverAccess.Locked ? Visibility.Collapsed : Visibility.Visible;
    public Visibility LockPlaceholderVisibility => CoverAccess == FileCoverAccess.Locked ? Visibility.Visible : Visibility.Collapsed;
    public Visibility TemporaryUnlockVisibility => CoverAccess == FileCoverAccess.TemporarilyUnlocked ? Visibility.Visible : Visibility.Collapsed;

    public string? CoverTheme => coverCache.Theme;

    public long CoverRevision => coverCache.Revision;
    internal bool HasCurrentLockedCover => coverAccess == FileCoverAccess.Locked && lockedCoverRevision == CoverRevision;

    internal void SetCoverAccess(FileCoverAccess access)
    {
        if (coverAccess == access)
        {
            if (access == FileCoverAccess.Locked) lockedCoverRevision = CoverRevision;
            return;
        }
        coverAccess = access;
        if (access == FileCoverAccess.Locked)
        {
            coverCache.Clear();
            lockedCoverRevision = CoverRevision;
            OnPropertyChanged(nameof(CoverImage));
        }
        OnPropertyChanged(nameof(CoverAccess));
        OnPropertyChanged(nameof(FilePlaceholderVisibility));
        OnPropertyChanged(nameof(LockPlaceholderVisibility));
        OnPropertyChanged(nameof(TemporaryUnlockVisibility));
    }

    public static SidebarDocumentItem FromPath(string path, string? displayLocation = null, DateTime? modifiedAt = null,
        string? displayName = null, bool isCloudPlaceholder = false)
    {
        DateTime modified = modifiedAt == DateTime.MinValue ? DateTime.MinValue : modifiedAt?.ToUniversalTime() ?? File.GetLastWriteTimeUtc(path);
        string? fallbackLocation = System.IO.Path.GetFileName(
            System.IO.Path.GetDirectoryName(path));
        return new SidebarDocumentItem(
            displayName ?? System.IO.Path.GetFileNameWithoutExtension(path),
            path,
            !string.IsNullOrWhiteSpace(displayLocation)
                ? displayLocation
                : string.IsNullOrWhiteSpace(fallbackLocation) ? "/" : fallbackLocation,
            modified) { IsCloudPlaceholder = isCloudPlaceholder };
    }

    public void SetDisplayLocation(string value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            DisplayLocation = value;
        }
    }

    public bool TrySetCover(ImageSource image, string theme, long revision, bool supersedePendingRenders = false)
    {
        if (coverAccess == FileCoverAccess.Locked || !coverCache.TryUpdate(image, theme, revision, supersedePendingRenders)) return false;
        OnPropertyChanged(nameof(CoverImage));
        return true;
    }

    internal long InvalidateCover()
    {
        coverCache.Invalidate();
        return coverCache.Revision;
    }

    public void RefreshAfterSave(bool invalidateCover = true) =>
        UpdateModifiedTime(File.GetLastWriteTimeUtc(Path), invalidateCover);

    internal void RefreshFromFolderScan(DateTime modified, bool placeholder = false)
    {
        bool materializationChanged = IsCloudPlaceholder != placeholder;
        IsCloudPlaceholder = placeholder;
        if (materializationChanged && modified == modifiedAtUtc) InvalidateCover();
        if (modified != modifiedAtUtc) UpdateModifiedTime(modified, invalidateCover: true);
    }

    private void UpdateModifiedTime(DateTime modified, bool invalidateCover)
    {
        modifiedAtUtc = modified;
        ModifiedText = FormatModifiedTime(modified);
        if (invalidateCover)
        {
            InvalidateCover();
        }
    }

    private static string FormatModifiedTime(DateTime modified) =>
        modified == default ? AppText.Get("LocalDrawing") : AppText.Format("DrawingModified", modified.ToLocalTime());

    public override string ToString() => DisplayName;
}
