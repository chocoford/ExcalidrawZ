using ExcalidrawZ.Storage.Documents;
using ExcalidrawZ.App.ViewModels;
using Microsoft.UI.Xaml.Controls;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private readonly Dictionary<string, LinkedFolderChangeMonitor> linkedFolderMonitors = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> pendingLinkedFolderChanges = new(StringComparer.OrdinalIgnoreCase);
    private bool refreshingLinkedFolderChanges;

    private void UpdateLinkedFolderMonitors()
    {
        if (isDisposed) return;
        var roots = LinkedStorageHeader.MenuItems.OfType<NavigationViewItem>()
            .Select(item => item.DataContext).OfType<SidebarLinkedFolderItem>().Select(item => item.Path)
            .Where(path => !IsPathInside(path, CloudDataPath)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string removed in linkedFolderMonitors.Keys.Where(path => !roots.Contains(path)).ToArray())
        { linkedFolderMonitors.Remove(removed, out var monitor); monitor?.Dispose(); }
        foreach (string root in roots.Where(path => !linkedFolderMonitors.ContainsKey(path) && Directory.Exists(path)))
        {
            try
            {
                linkedFolderMonitors[root] = new(root, changes => DispatcherQueue.TryEnqueue(() =>
                {
                    if (isDisposed || !linkedFolderMonitors.ContainsKey(root)) return;
                    foreach (string path in changes) pendingLinkedFolderChanges.Add(path);
                    _ = RefreshChangedLinkedFoldersAsync();
                }));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            { System.Diagnostics.Debug.WriteLine($"Could not monitor linked folder: {error.Message}"); }
        }
    }

    private async Task RefreshChangedLinkedFoldersAsync()
    {
        if (refreshingLinkedFolderChanges) return;
        refreshingLinkedFolderChanges = true;
        try
        {
            while (!isDisposed && pendingLinkedFolderChanges.Count > 0)
            {
                string[] changes = pendingLinkedFolderChanges.ToArray(); pendingLinkedFolderChanges.Clear();
                string[] folders = linkedFolderEntries.Keys.Concat(linkedFolderMonitors.Keys)
                    .Where(folder => changes.Any(path => IsPathInside(folder, path) ||
                        string.Equals(Path.GetDirectoryName(path), folder, StringComparison.OrdinalIgnoreCase)))
                    .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(path => path.Length).ToArray();
                foreach (string folder in folders)
                {
                    if (isDisposed) return;
                    if (FindLinkedFolderRoot(folder) is null) continue;
                    if (!Directory.Exists(folder) && !linkedFolderMonitors.ContainsKey(folder)) continue;
                    try
                    {
                        if (linkedFolderLoads.TryGetValue(folder, out Task? pending)) await pending;
                        await LoadLinkedFolderContentsAsync(folder);
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or OperationCanceledException)
                    { System.Diagnostics.Debug.WriteLine($"Linked folder refresh: {error.Message}"); }
                }
            }
        }
        finally { refreshingLinkedFolderChanges = false; }
    }

    private void DisposeLinkedFolderMonitors()
    { foreach (var monitor in linkedFolderMonitors.Values) monitor.Dispose(); linkedFolderMonitors.Clear(); pendingLinkedFolderChanges.Clear(); }
}
