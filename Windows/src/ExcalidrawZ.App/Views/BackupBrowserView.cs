using ExcalidrawZ.Storage.Documents;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;

namespace ExcalidrawZ.App.Views;

public sealed class BackupBrowserView : Grid
{
    private readonly Grid navigation = new() { RowSpacing = 12, Margin = new(12, 16, 12, 16), RowDefinitions = { new() { Height = GridLength.Auto }, new() { Height = new(1, GridUnitType.Star) } } };
    private readonly BackupDetailView detail = new();
    private readonly ScrollViewer detailScroll = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly TextBlock heading = BackupViewFormatting.Title("Snapshots", 14);
    private readonly TextBlock caption = SettingsFormLayout.Text("");
    private readonly ProgressRing progress = new() { Width = 16, Height = 16, IsActive = false, Visibility = Visibility.Collapsed };
    private readonly ListView dates = new() { SelectionMode = ListViewSelectionMode.None };
    private readonly TreeView files = new() { SelectionMode = TreeViewSelectionMode.Single };
    private readonly Button back = new() { Content = BackupViewFormatting.IconLabel(Symbol.Back, "All snapshots"), HorizontalAlignment = HorizontalAlignment.Left, Padding = new(8, 6, 8, 6) };
    private readonly TextBlock empty = SettingsFormLayout.Text(AppText.Get("NoSnapshotsSaved_7ee32d0"));
    private LibraryBackupRecord? selected;
    private LibraryBackupFile? selectedFile;
    private bool browsing, updating;

    public event Action<LibraryBackupRecord, LibraryBackupFile>? PreviewRequested;
    public event Action<LibraryBackupRecord, LibraryBackupFile>? RestoreRequested;
    public event Action<LibraryBackupRecord>? ExportRequested;
    public event Action<LibraryBackupRecord>? DeleteRequested;

    public BackupBrowserView()
    {
        // The Settings host supplies the available window height. Each pane
        // scrolls internally, so content and routes cannot resize the viewport.
        ColumnDefinitions.Add(new() { Width = new(240) });
        ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        RowDefinitions.Add(new() { Height = new(1, GridUnitType.Star) });
        RowDefinitions.Add(new() { Height = new(0) });
        StackPanel navigationHeader = new() { Spacing = 12 };
        navigationHeader.Children.Add(back);
        StackPanel title = new() { Spacing = 4, Margin = new(8, 0, 8, 0) };
        StackPanel summary = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
        summary.Children.Add(caption); summary.Children.Add(progress);
        title.Children.Add(heading); title.Children.Add(summary); navigationHeader.Children.Add(title); navigation.Children.Add(navigationHeader);
        Grid.SetRow(dates, 1); Grid.SetRow(files, 1); Grid.SetRow(empty, 1); empty.VerticalAlignment = VerticalAlignment.Top;
        navigation.Children.Add(dates); navigation.Children.Add(files); navigation.Children.Add(empty); Children.Add(navigation);
        detailScroll.Content = detail; Grid.SetColumn(detailScroll, 1); Children.Add(detailScroll);
        Border divider = new() { Style = (Style)Application.Current.Resources["SettingsFormSeparatorStyle"], Width = 1, Height = double.NaN, Margin = new(0), HorizontalAlignment = HorizontalAlignment.Right };
        Children.Add(divider);
        AutomationProperties.SetName(dates, AppText.Get("BackupDates_6c91a3e")); AutomationProperties.SetName(files, AppText.Get("BackupFiles_045b38a"));
        back.Style = (Style)Application.Current.Resources["SubtleButtonStyle"];
        files.ItemTemplate = (DataTemplate)XamlReader.Load("""
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
              <TreeViewItem IsExpanded="{Binding IsExpanded, Mode=TwoWay}" ItemsSource="{Binding Children}">
                <Grid ColumnDefinitions="Auto,*" ColumnSpacing="8" Padding="0,4">
                  <FontIcon Glyph="{Binding Content.Glyph}" FontSize="16" />
                  <TextBlock Grid.Column="1" Text="{Binding Content.Name}" FontSize="14" TextTrimming="CharacterEllipsis" VerticalAlignment="Center" />
                </Grid>
              </TreeViewItem>
            </DataTemplate>
            """);
        files.SelectionChanged += (_, _) =>
        {
            if (updating) return;
            if (files.SelectedNode?.Content is BackupTreeEntry { File: { } file }) SelectFile(file);
            else ShowOverview();
        };
        back.Click += (_, _) =>
        {
            selected = null; selectedFile = null; browsing = false;
            updating = true; try { files.SelectedNode = null; } finally { updating = false; }
            UpdateNavigation(); detail.ShowWelcome(dates.Items.Count > 0); ResetDetailScroll(); dates.Focus(FocusState.Programmatic);
        };
        detail.OverviewRequested += ShowOverview;
        detail.RestoreRequested += () => { if (selected is { } record && selectedFile is { } file) RestoreRequested?.Invoke(record, file); };
        detail.ExportRequested += () => { if (selected is { } record) ExportRequested?.Invoke(record); };
        detail.DeleteRequested += () => { if (selected is { } record) DeleteRequested?.Invoke(record); };
        SizeChanged += (_, args) =>
        {
            bool narrow = args.NewSize.Width < 620;
            divider.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
            ColumnDefinitions[0].Width = narrow ? new(1, GridUnitType.Star) : new(240);
            ColumnDefinitions[1].Width = narrow ? new(0) : new(1, GridUnitType.Star);
            Grid.SetColumn(detailScroll, narrow ? 0 : 1); Grid.SetRow(detailScroll, narrow ? 1 : 0);
            RowDefinitions[0].Height = narrow ? new(Math.Min(240, args.NewSize.Height * 0.4)) : new(1, GridUnitType.Star);
            RowDefinitions[1].Height = narrow ? new(1, GridUnitType.Star) : new(0);
        };
        UpdateNavigation(); detail.ShowWelcome(false);
    }

    public void SetBusy(bool value)
    {
        detail.SetBusy(value);
        progress.IsActive = value; progress.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    public void SetBackups(IReadOnlyList<LibraryBackupRecord> records)
    {
        updating = true;
        try
        {
            string? selectedId = selected?.Id;
            dates.Items.Clear();
            foreach (var record in records)
            {
                StackPanel label = BackupViewFormatting.Label(BackupViewFormatting.Day(record.CreatedAt) + " · " + BackupViewFormatting.Time(record.CreatedAt),
                    BackupViewFormatting.Files(record.Files.Count) + " · " + BackupViewFormatting.Size(record.Files.Sum(file => file.Length)));
                label.Margin = new(0, 6, 0, 6);
                Button open = new() { Content = label, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Style = (Style)Application.Current.Resources["SubtleButtonStyle"] };
                open.Click += (_, _) => SelectBackup(record);
                AutomationProperties.SetName(open, BackupViewFormatting.Date(record.CreatedAt) + ", " + BackupViewFormatting.Time(record.CreatedAt));
                ListViewItem item = new() { Content = open, Padding = new(0), IsTabStop = false, HorizontalContentAlignment = HorizontalAlignment.Stretch };
                dates.Items.Add(item);
                if (record.Id == selectedId) selected = record;
            }
            if (selectedId is not null && !records.Any(record => record.Id == selectedId))
            {
                selected = null; selectedFile = null; browsing = false; files.RootNodes.Clear();
            }
        }
        finally { updating = false; }
        UpdateNavigation();
        // Snapshots are immutable: refreshing the list must not discard the current preview.
        if (selected is null) { detail.ShowWelcome(records.Count > 0); ResetDetailScroll(); }
    }

    private void UpdateNavigation()
    {
        back.Visibility = files.Visibility = browsing ? Visibility.Visible : Visibility.Collapsed;
        dates.Visibility = !browsing && dates.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        empty.Visibility = !browsing && dates.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        heading.Text = browsing && selected is not null ? BackupViewFormatting.Day(selected.CreatedAt) + " · " + BackupViewFormatting.Time(selected.CreatedAt) : AppText.Get("Snapshots_f187f78");
        caption.Text = browsing && selected is not null ? BackupViewFormatting.Files(selected.Files.Count) + " · " + BackupViewFormatting.Size(selected.Files.Sum(file => file.Length)) : AppText.Format("NSaved_c5d062f", dates.Items.Count);
    }

    private void SelectBackup(LibraryBackupRecord record)
    {
        if (selected?.Id == record.Id) return;
        selected = record; selectedFile = null; browsing = true; updating = true;
        try
        {
            files.RootNodes.Clear();
            foreach (var file in record.Files)
            {
                var parts = file.DisplayPath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
                IList<TreeViewNode> children = files.RootNodes;
                for (int index = 0; index < parts.Length - 1; index++)
                {
                    var folder = children.FirstOrDefault(node => node.Content is BackupTreeEntry { File: null } entry && entry.Name == parts[index]);
                    if (folder is null) { folder = new() { Content = new BackupTreeEntry(parts[index], null), IsExpanded = true }; children.Add(folder); }
                    children = folder.Children;
                }
                children.Add(new TreeViewNode { Content = new BackupTreeEntry(parts.Length > 0 ? parts[^1] : file.DisplayPath, file) });
            }
        }
        finally { updating = false; }
        UpdateNavigation(); ShowOverview();
    }

    private void ShowOverview()
    {
        selectedFile = null;
        updating = true; try { files.SelectedNode = null; } finally { updating = false; }
        if (selected is { } record) { detail.ShowSnapshot(record); ResetDetailScroll(); }
    }
    private void SelectFile(LibraryBackupFile file)
    {
        if (selected is not { } record || selectedFile?.RelativePath == file.RelativePath) return;
        selectedFile = file; detail.ShowFile(record, file); ResetDetailScroll(); PreviewRequested?.Invoke(record, file);
    }
    private void ResetDetailScroll() => detailScroll.ChangeView(null, 0, null, disableAnimation: true);
    public void SetPreview(string backupId, string relativePath, ImageSource image) => detail.SetPreview(backupId, relativePath, image);
    public void ShowPreviewError(string backupId, string relativePath, string message) => detail.ShowPreviewError(backupId, relativePath, message);
    public void ShowLockedPreview(string backupId, string relativePath, Action unlock, Action recovery, string? error = null) =>
        detail.ShowLockedPreview(backupId, relativePath, unlock, recovery, error);
}

public sealed record BackupTreeEntry(string Name, LibraryBackupFile? File)
{
    public string Glyph => File is null ? "\uE8B7" : "\uE8A5";
    public override string ToString() => Name;
}
