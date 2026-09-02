using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ExcalidrawZ.App.ViewModels;

public sealed class MainWindowViewModel : ObservableObject
{
    private string documentName = "No document";
    private string statusText = "Starting WebView2…";
    private bool isCanvasReady;
    private bool isDirty;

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

    public ObservableCollection<SidebarDocumentItem> FilteredDocuments { get; } = [];

    public void AddOrPromoteRecentDocument(string path)
    {
        SidebarDocumentItem? existing = RecentDocuments.FirstOrDefault(
            item => string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            RecentDocuments.Remove(existing);
        }

        RecentDocuments.Insert(0, SidebarDocumentItem.FromPath(path));
        FilterDocuments();
    }

    public void FilterDocuments(string? query = null)
    {
        IEnumerable<SidebarDocumentItem> documents = RecentDocuments;
        if (!string.IsNullOrWhiteSpace(query))
        {
            documents = documents.Where(item =>
                item.DisplayName.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                item.Path.Contains(query, StringComparison.CurrentCultureIgnoreCase));
        }

        FilteredDocuments.Clear();
        foreach (SidebarDocumentItem document in documents)
        {
            FilteredDocuments.Add(document);
        }
    }
}

public sealed record SidebarDocumentItem(
    string DisplayName,
    string Path,
    string FolderName,
    string ModifiedText)
{
    public static SidebarDocumentItem FromPath(string path)
    {
        DateTime modified = File.GetLastWriteTime(path);
        string modifiedText = modified == default
            ? "Local drawing"
            : $"Modified {modified:g}";
        return new SidebarDocumentItem(
            System.IO.Path.GetFileNameWithoutExtension(path),
            path,
            System.IO.Path.GetDirectoryName(path) ?? path,
            modifiedText);
    }

    public override string ToString() => DisplayName;
}
