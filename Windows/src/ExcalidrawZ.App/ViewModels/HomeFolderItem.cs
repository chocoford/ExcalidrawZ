using CommunityToolkit.Mvvm.ComponentModel;
using ExcalidrawZ.Storage.Cloud;

namespace ExcalidrawZ.App.ViewModels;

public sealed class HomeFolderItem(string displayName, string path, string details) : ObservableObject
{
    private string details = details;
    private string displayName = displayName;
    private CloudSyncProgress? cloudStatus;
    public string DisplayName { get => displayName; set => SetProperty(ref displayName, value); }
    public string Path { get; } = path;
    public string Details { get => details; set => SetProperty(ref details, value); }
    public CloudSyncProgress? CloudStatus { get => cloudStatus; set => SetProperty(ref cloudStatus, value); }
}
