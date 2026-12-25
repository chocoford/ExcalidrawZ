using ExcalidrawZ.Storage.Cloud;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace ExcalidrawZ.App.Views;

public sealed partial class CloudFolderPickerView : UserControl, IDisposable
{
    private readonly Func<string, CancellationToken, Task<IReadOnlyList<CloudItem>>> listFolders;
    private readonly Func<string, bool> selectable;
    private readonly Stack<(string Id, string Name)> ancestors = new();
    private readonly CancellationTokenSource cancellation = new();
    private string folderId = "root", folderName = "Root";
    private bool busy, hasLoaded, disposed;
    public event EventHandler? CloseRequested;
    public event EventHandler<(string Id, string Name)>? FolderSelected;

    public CloudFolderPickerView(ICloudStorageProvider provider) : this(provider.ListAsync) { }

    internal CloudFolderPickerView(Func<string, CancellationToken, Task<IReadOnlyList<CloudItem>>> listFolders, Func<string, bool>? selectable = null)
    {
        this.listFolders = listFolders;
        this.selectable = selectable ?? (_ => true);
        InitializeComponent();
    }

    public async Task<bool> InitializeAsync(string id = "root", string name = "Root")
    {
        if (!await LoadAsync(id, name)) return false;
        ancestors.Clear(); UpdatePath(); UpdateControls(); return true;
    }

    private async void FolderList_ItemClick(object sender, ItemClickEventArgs args)
    {
        // Bind items as CloudItem data rather than relying on the clicked
        // container or its visual content to be a ListViewItem.
        if (busy || disposed || args.ClickedItem is not CloudItem { IsFolder: true } item) return;
        var parent = (folderId, folderName);
        if (await LoadAsync(item.Id, item.Name)) { ancestors.Push(parent); UpdatePath(); }
        UpdateControls();
    }

    private async void Back_Click(object sender, RoutedEventArgs args)
    {
        if (busy || disposed || !ancestors.TryPeek(out var parent)) return;
        if (await LoadAsync(parent.Id, parent.Name)) { ancestors.Pop(); UpdatePath(); }
        UpdateControls();
    }

    private async Task<bool> LoadAsync(string id, string name)
    {
        if (busy || disposed || cancellation.IsCancellationRequested) return false;
        var token = cancellation.Token;
        busy = true; LoadError.IsOpen = false; UpdateControls();
        try
        {
            var entries = await listFolders(id, token); token.ThrowIfCancellationRequested();
            if (disposed) return false;
            var folders = entries.Where(item => item.IsFolder).OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
            FolderList.ItemsSource = folders;
            EmptyState.Visibility = folders.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            folderId = id; folderName = name; hasLoaded = true; return true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return false; }
        catch (Exception exception)
        {
            if (!disposed) { LoadError.Message = exception.Message; LoadError.IsOpen = true; }
            return false;
        }
        finally { busy = false; UpdateControls(); }
    }

    private void UpdatePath()
    {
        if (disposed) return;
        CurrentPath.Text = string.Join(" / ", ancestors.Reverse().Select(folder => folder.Name).Append(folderName));
        ToolTipService.SetToolTip(CurrentPath, CurrentPath.Text);
    }

    private void UpdateControls()
    {
        if (disposed) return;
        bool active = !busy && !cancellation.IsCancellationRequested;
        FolderList.IsEnabled = active;
        BackButton.IsEnabled = active && ancestors.Count > 0;
        SelectButton.IsEnabled = active && hasLoaded && selectable(folderId);
        LoadingRing.IsActive = busy;
        LoadingRing.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Select_Click(object sender, RoutedEventArgs args)
    {
        if (!busy && !disposed && hasLoaded && !cancellation.IsCancellationRequested && selectable(folderId))
            FolderSelected?.Invoke(this, (folderId, folderName));
    }

    private void Close_Click(object sender, RoutedEventArgs args) => Close();

    private void Close_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    { args.Handled = true; Close(); }

    private void Close()
    { Cancel(); CloseRequested?.Invoke(this, EventArgs.Empty); }

    public void Cancel()
    { if (!disposed) cancellation.Cancel(); }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true; cancellation.Cancel(); cancellation.Dispose();
    }
}
