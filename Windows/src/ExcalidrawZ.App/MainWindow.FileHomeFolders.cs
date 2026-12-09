using ExcalidrawZ.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private void UpdateFileHomeFolders(string path)
    {
        var folders = linkedFolderEntries.TryGetValue(path, out var entries)
            ? entries.Where(entry => entry.IsDirectory).Select(entry => (Name: entry.Name, Path: entry.Path))
            : groupNavigationItems.Keys.Where(folder => string.Equals(Path.GetDirectoryName(folder), path, StringComparison.OrdinalIgnoreCase))
                .Select(folder => (Name: GetGroupDisplayName(folder), Path: folder));
        HomeFolderItem[] desired = folders.OrderBy(folder => folder.Name, StringComparer.CurrentCultureIgnoreCase).Select(folder =>
        {
            var item = ViewModel.GroupFolders.FirstOrDefault(item => item.Path.Equals(folder.Path, StringComparison.OrdinalIgnoreCase))
                ?? new HomeFolderItem(folder.Name, folder.Path, AppText.Get("FileHomeFolderLabel"));
            item.DisplayName = folder.Name;
            item.Details = linkedFolderEntries.TryGetValue(folder.Path, out var contents)
                ? contents.Count == 1 ? AppText.Get("FileHomeSingleItem") : AppText.Format("Items_07726fb", contents.Count)
                : AppText.Get("FileHomeFolderLabel");
            return item;
        }).ToArray();
        for (int index = 0; index < desired.Length; index++)
        {
            int previous = ViewModel.GroupFolders.IndexOf(desired[index]);
            if (previous < 0) ViewModel.GroupFolders.Insert(index, desired[index]);
            else if (previous != index) ViewModel.GroupFolders.Move(previous, index);
        }
        while (ViewModel.GroupFolders.Count > desired.Length) ViewModel.GroupFolders.RemoveAt(ViewModel.GroupFolders.Count - 1);
    }

    private async void FileHomeFolder_Click(object sender, RoutedEventArgs args)
    {
        if (sender is not FrameworkElement { DataContext: HomeFolderItem folder }) return;
        if (libraryWorkspace.IsInLibrary(folder.Path)) OpenGroup(folder.Path);
        else await OpenLinkedFolderAsync(folder.Path);
    }

    private void FileHomeFolder_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        if (sender is not FrameworkElement { DataContext: HomeFolderItem folder } element) return;
        args.Handled = true;
        MenuFlyout menu = libraryWorkspace.IsInLibrary(folder.Path)
            ? CreateGroupContextFlyout(CreateSidebarGroup(folder.Path))
            : CreateLinkedFolderContextFlyout(new(folder.DisplayName, folder.Path));
        menu.ShowAt(element);
    }
}
