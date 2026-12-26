using ExcalidrawZ.App.ViewModels;
using ExcalidrawZ.App.Views;
using ExcalidrawZ.Storage.Documents;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Domain.Preferences;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private ScreenAnnotationPreferences ResolveAnnotationDestinations(ScreenAnnotationPreferences options)
    {
        options = options.Copy(); options.Normalize();
        options.ResolveManagedFiles(path => libraryCatalog.Find(path)?.Id,
            id => libraryCatalog.Find(id) is { State: LibraryItemState.Active } item ? item.Path : null);
        if (!ShowsMyFiles && (options.Destination == "my-files" || options.FilePath is { } destination && !IsDrawingVisible(destination)))
            options.Destination = "location";
        return options;
    }

    private async Task<string?> ChooseAnnotationFileAsync(AuxiliaryCanvasWindow window)
    {
        XamlRoot xamlRoot = window.AnnotationXamlRoot;
        CancellationToken token = window.AnnotationCancellation;
        var entries = ShowsMyFiles ? await DrawingFileBrowser.ReadFolderAsync(libraryRootPath, token) : [];
        var groups = entries.Where(entry => entry.IsDirectory)
            .OrderBy(entry => !string.Equals(entry.Path, defaultGroupPath, StringComparison.OrdinalIgnoreCase))
            .Select(entry => new DrawingBrowserLocation(GetGroupDisplayName(entry.Path), entry.Path)).ToArray();
        var folders = LinkedStorageHeader.MenuItems.OfType<NavigationViewItem>().Select(item => item.DataContext)
            .OfType<SidebarLinkedFolderItem>().Select(folder => new DrawingBrowserLocation(folder.DisplayName, folder.Path)).ToArray();
        string? selected = null; bool browse = false;
        using DrawingFileBrowserView content = new(groups, folders, entry => { selected = entry.Path; return Task.CompletedTask; });
        content.ConfigureAsFilePicker();
        ContentDialog dialog = new() { XamlRoot = xamlRoot, RequestedTheme = RootGrid.ActualTheme,
            Content = content, HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
        dialog.Resources["ContentDialogMinWidth"] = 280d; dialog.Resources["ContentDialogMaxWidth"] = 880d;
        void Layout()
        { content.Width = Math.Max(232, Math.Min(832, xamlRoot.Size.Width - 112)); content.Height = Math.Max(240, Math.Min(520, xamlRoot.Size.Height - 128)); }
        void Changed(XamlRoot sender, XamlRootChangedEventArgs args) => Layout();
        content.CloseRequested += (_, _) => dialog.Hide();
        content.BrowseRequested += (_, _) => { browse = true; dialog.Hide(); };
        dialog.Opened += async (_, _) => await content.InitializeAsync(defaultGroupPath);
        Layout(); xamlRoot.Changed += Changed;
        using var registration = token.Register(() => DispatcherQueue.TryEnqueue(() => dialog.Hide()));
        try { await dialog.ShowAsync(); }
        finally { xamlRoot.Changed -= Changed; }
        if (browse && !window.IsClosed)
        {
            FileOpenPicker picker = new() { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
            picker.FileTypeFilter.Add(".excalidraw");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, window.NativeHandle);
            selected = (await picker.PickSingleFileAsync())?.Path;
        }
        token.ThrowIfCancellationRequested();
        return selected is not null && IsDrawingVisible(selected) ? selected : null;
    }
}
