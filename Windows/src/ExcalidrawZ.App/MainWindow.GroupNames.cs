using ExcalidrawZ.Domain.Documents;
using Microsoft.UI.Xaml.Controls;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private string GetGroupDisplayName(string path) => libraryCatalog.IsInitialized && libraryCatalog.Contains(path) && libraryCatalog.Find(path) is { } item
        ? item.Name : LibraryGroupDisplayNames.GroupName(path, defaultGroupPath, preferencesService.Preferences.DefaultGroupName);

    private IEnumerable<string> LibraryGroupPaths(string parent) => libraryCatalog.Children(parent)
        .Where(item => item.Kind == LibraryItemKind.Group).Select(item => item.Path);

    private void EnsureGroupNameAvailable(string parent, string name, string? sourcePath = null)
    {
        string validName = LibraryGroupDisplayNames.Validate(name);
        if (Directory.EnumerateDirectories(parent).Any(path =>
            !string.Equals(path, sourcePath, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(GetGroupDisplayName(path), validName, StringComparison.OrdinalIgnoreCase)))
            throw new IOException(AppText.Format("AGroupNamedAlreadyExists_1601954", validName));
    }

    private async Task RenameDefaultGroupAsync(string name)
    {
        // Match the macOS group's stable identity: this changes metadata, without moving
        // drawings, invalidating history or reopening the active canvas.
        await preferencesService.RenameDefaultGroupAsync(name);
        if (groupNavigationItems.TryGetValue(defaultGroupPath, out NavigationViewItem? row))
        {
            SidebarGroupItem group = CreateSidebarGroup(defaultGroupPath);
            row.Content = group.DisplayName; row.DataContext = group; row.Tag = group;
            row.ContextFlyout = CreateGroupContextFlyout(group);
        }
        foreach (var folder in ViewModel.GroupFolders.Where(folder => string.Equals(folder.Path, defaultGroupPath, StringComparison.OrdinalIgnoreCase)))
            folder.DisplayName = GetGroupDisplayName(folder.Path);
        RefreshDocumentDisplayLocations();
        foreach (var (path, item) in documentNavigationItems)
            ToolTipService.SetToolTip(item, GetDocumentDisplayLocation(path));
        if (string.Equals(activeGroupPath, defaultGroupPath, StringComparison.OrdinalIgnoreCase))
            FileHomeTitleText.Text = GetGroupDisplayName(activeGroupPath);
        UpdateWindowHeader();
        ViewModel.StatusText = AppText.Format("RenamedGroupTo_562d503", preferencesService.Preferences.DefaultGroupName);
    }
}
