using ExcalidrawZ.App.Views;
using ExcalidrawZ.Storage.Cloud;
using ExcalidrawZ.Storage.Documents;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private async Task<string?> PickLinkedDrawingDestinationAsync()
    {
        const string root = "linked-locations";
        using CloudFolderPickerView picker = new(async (id, token) =>
        {
            if (id == root)
                return linkedFolderNavigationItems.Values.Select(item => item.DataContext).OfType<SidebarLinkedFolderItem>()
                    .Where(folder => Directory.Exists(folder.Path) && FindLinkedFolderRoot(folder.Path)?.Path == folder.Path)
                    .Select(folder => new CloudItem(folder.Path, folder.DisplayName, true, null)).ToArray();
            if (FindLinkedFolderRoot(id) is null) return [];
            var entries = await DrawingFileBrowser.ReadFolderAsync(id, token);
            return entries.Where(entry => entry.IsDirectory).Select(entry => new CloudItem(entry.Path, entry.Name, true, null)).ToArray();
        }, id => id != root);
        var folder = await PickCloudFolderAsync(picker, root, AppText.Get("LinkedStorage"));
        return folder?.Id;
    }
}
