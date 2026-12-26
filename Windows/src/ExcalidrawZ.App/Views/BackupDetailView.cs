using ExcalidrawZ.Storage.Documents;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace ExcalidrawZ.App.Views;

public sealed class BackupDetailView : UserControl
{
    private readonly List<Control> actions = [];
    private LibraryBackupRecord? record;
    private LibraryBackupFile? file;
    private Image? preview;
    private ProgressRing? progress;
    private StackPanel? loading, failure;
    private bool busy;
    public event Action? OverviewRequested;
    public event Action? RestoreRequested;
    public event Action? ExportRequested;
    public event Action? DeleteRequested;

    public void SetBusy(bool value) { busy = value; foreach (var action in actions) action.IsEnabled = !busy; }
    public void ShowWelcome(bool hasBackups)
    {
        record = null; file = null; actions.Clear();
        StackPanel body = Intro(); body.Children.Add(BackupViewFormatting.Hero());
        body.Children.Add(CenteredTitle(AppText.Get(hasBackups ? "BackupChooseSnapshot" : "BackupEmptyTitle")));
        body.Children.Add(CenteredCopy(AppText.Get(hasBackups ? "BackupChooseDate" : "BackupEmptyDescription")));
        StackPanel notes = new() { Spacing = 16, Margin = new(0, 8, 0, 0) };
        notes.Children.Add(Info(Symbol.Clock, AppText.Get("BackupDailySnapshots"), AppText.Get("BackupDailySnapshotsDescription")));
        notes.Children.Add(Info(Symbol.Copy, AppText.Get("BackupRestoreSeparateCopy"), AppText.Get("BackupRestoreSeparateCopyDescription"))); body.Children.Add(notes);
        Content = Center(body);
    }
    public void ShowSnapshot(LibraryBackupRecord snapshot)
    {
        record = snapshot; file = null; actions.Clear();
        StackPanel body = Intro(); body.Children.Add(BackupViewFormatting.Hero()); body.Children.Add(CenteredTitle(BackupViewFormatting.Date(snapshot.CreatedAt)));
        body.Children.Add(CenteredCopy(AppText.Format("BackupSnapshotTime", BackupViewFormatting.Time(snapshot.CreatedAt))));
        Grid stats = new() { ColumnSpacing = 12, Margin = new(0, 6, 0, 6), ColumnDefinitions = { new() { Width = new(1, GridUnitType.Star) }, new() { Width = new(1, GridUnitType.Star) } } };
        stats.Children.Add(Stat(AppText.Get("BackupContents"), BackupViewFormatting.Files(snapshot.Files.Count)));
        var size = Stat(AppText.Get("BackupTotalSize"), BackupViewFormatting.Size(snapshot.Files.Sum(value => value.Length))); Grid.SetColumn(size, 1); stats.Children.Add(size); body.Children.Add(stats);
        body.Children.Add(CenteredCopy(AppText.Get("BackupChoosePreview")));
        StackPanel commands = new() { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        commands.Children.Add(Command(Symbol.Share, AppText.Get("Export") + "…", () => ExportRequested?.Invoke(), primary: true)); commands.Children.Add(More()); body.Children.Add(commands);
        Content = Center(body);
    }
    public void ShowFile(LibraryBackupRecord snapshot, LibraryBackupFile entry)
    {
        record = snapshot; file = entry; actions.Clear();
        StackPanel body = new() { Spacing = 14, Margin = new(24, 20, 24, 24) };
        HyperlinkButton context = new() { Content = AppText.Get("Snapshot_6846493") + BackupViewFormatting.Date(snapshot.CreatedAt), Padding = new(0), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Left };
        context.Click += (_, _) => OverviewRequested?.Invoke(); body.Children.Add(context);
        Grid header = new() { ColumnSpacing = 12, ColumnDefinitions = { new() { Width = new(1, GridUnitType.Star) }, new() { Width = GridLength.Auto } } };
        header.Children.Add(BackupViewFormatting.Title(Path.GetFileNameWithoutExtension(entry.DisplayPath), 18)); var more = More(); Grid.SetColumn(more, 1); header.Children.Add(more); body.Children.Add(header);
        body.Children.Add(SettingsFormLayout.Text(entry.DisplayPath));
        Grid fileActions = new() { ColumnSpacing = 12, RowSpacing = 8, ColumnDefinitions = { new() { Width = new(1, GridUnitType.Star) }, new() { Width = GridLength.Auto } }, RowDefinitions = { new() { Height = GridLength.Auto }, new() { Height = GridLength.Auto } } };
        TextBlock metadata = SettingsFormLayout.Text(BackupViewFormatting.Size(entry.Length) + " · " + BackupViewFormatting.Time(snapshot.CreatedAt)); metadata.VerticalAlignment = VerticalAlignment.Center; fileActions.Children.Add(metadata);
        Button restore = Command(Symbol.Undo, AppText.Get("BackupRestoreCopy"), () => RestoreRequested?.Invoke(), primary: true); Grid.SetColumn(restore, 1); fileActions.Children.Add(restore);
        fileActions.SizeChanged += (_, args) => { bool narrow = args.NewSize.Width < 300; Grid.SetRow(restore, narrow ? 1 : 0); Grid.SetColumn(restore, narrow ? 0 : 1); Grid.SetColumnSpan(restore, narrow ? 2 : 1); restore.HorizontalAlignment = narrow ? HorizontalAlignment.Left : HorizontalAlignment.Right; fileActions.RowSpacing = narrow ? 8 : 0; };
        body.Children.Add(fileActions);
        preview = new() { Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        preview.ImageOpened += (_, _) => SizeImage();
        Grid stage = new() { MinHeight = 240, Height = 280 }; stage.Children.Add(preview);
        loading = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Spacing = 10 };
        progress = new() { Width = 24, Height = 24, IsActive = true, HorizontalAlignment = HorizontalAlignment.Center };
        loading.Children.Add(progress); loading.Children.Add(SettingsFormLayout.Text(AppText.Get("PreparingPreview_11e66e1"))); stage.Children.Add(loading);
        failure = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Spacing = 8, Margin = new(20), Visibility = Visibility.Collapsed }; stage.Children.Add(failure);
        Border viewport = new() { CornerRadius = new(8), BorderThickness = new(1), BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"], Background = (Brush)Application.Current.Resources["ControlFillColorSecondaryBrush"], Padding = new(12), Child = stage };
        AutomationProperties.SetName(viewport, AppText.Get("BackupDrawingPreview_315ed98")); body.Children.Add(viewport);
        body.Children.Add(SettingsFormLayout.Text(AppText.Get("RestoringCreatesASeparateFile_cc6a54f")));
        Content = body;
    }
    public void SetPreview(string id, string path, ImageSource image)
    {
        if (!Matches(id, path) || preview is null || loading is null || failure is null) return;
        preview.Source = image; loading.Visibility = failure.Visibility = Visibility.Collapsed; if (progress is not null) progress.IsActive = false; SizeImage();
    }
    public void ShowPreviewError(string id, string path, string message)
    {
        if (!Matches(id, path) || failure is null || loading is null) return;
        loading.Visibility = Visibility.Collapsed; if (progress is not null) progress.IsActive = false; failure.Children.Clear(); failure.Visibility = Visibility.Visible;
        failure.Children.Add(BackupViewFormatting.Icon(Symbol.Important, 24)); failure.Children.Add(BackupViewFormatting.Title(AppText.Get("PreviewUnavailable_b99fa6c"), 14)); failure.Children.Add(SettingsFormLayout.Text(message));
    }
    public void ShowLockedPreview(string id, string path, Action unlock, Action recovery, string? error = null)
    {
        if (!Matches(id, path) || failure is null || loading is null) return;
        if (preview is not null) preview.Source = null;
        loading.Visibility = Visibility.Collapsed; if (progress is not null) progress.IsActive = false;
        failure.Children.Clear(); failure.Visibility = Visibility.Visible;
        LockedDrawingUnlockView gate = new(AppText.Get("BackupLockedTitle")) { Spacing = 10, Margin = new(4) };
        gate.Message.Text = error ?? AppText.Get("BackupLockedExplanation");
        gate.SystemUnlock.Click += (_, _) => unlock(); gate.Recovery.Click += (_, _) => recovery();
        failure.Children.Add(gate);
    }
    private bool Matches(string id, string path) => record?.Id == id && file?.RelativePath == path;
    private void SizeImage()
    {
        if (preview?.Source is BitmapSource { PixelWidth: > 0, PixelHeight: > 0 } bitmap)
        { preview.MaxWidth = bitmap.PixelWidth / (XamlRoot?.RasterizationScale ?? 1); preview.MaxHeight = bitmap.PixelHeight / (XamlRoot?.RasterizationScale ?? 1); }
    }
    private Button Command(Symbol icon, string text, Action invoke, bool primary = false)
    {
        Button button = new() { Content = BackupViewFormatting.IconLabel(icon, text), IsEnabled = !busy };
        AutomationProperties.SetName(button, text); if (primary) button.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        button.Click += (_, _) => invoke(); actions.Add(button); return button;
    }
    private Button More()
    {
        MenuFlyout menu = new(); MenuFlyoutItem delete = new() { Text = AppText.Get("DeleteBackup_74d9a7c"), Foreground = (Brush)Application.Current.Resources["SystemFillColorCriticalBrush"], IsEnabled = !busy };
        delete.Click += (_, _) => DeleteRequested?.Invoke(); menu.Items.Add(delete); actions.Add(delete);
        Button button = new() { Content = BackupViewFormatting.Icon(Symbol.More, 16), Flyout = menu, Style = (Style)Application.Current.Resources["SubtleButtonStyle"], IsEnabled = !busy };
        AutomationProperties.SetName(button, AppText.Get("BackupActions_958a817")); actions.Add(button); return button;
    }
    private static StackPanel Intro() => new() { Spacing = 16, MaxWidth = 440, Margin = new(24), HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center };
    private static Grid Center(FrameworkElement content) { Grid grid = new() { MinHeight = 440 }; grid.Children.Add(content); return grid; }
    private static TextBlock CenteredTitle(string text) { var title = BackupViewFormatting.Title(text, 24); title.TextAlignment = TextAlignment.Center; return title; }
    private static TextBlock CenteredCopy(string text) { var label = SettingsFormLayout.Text(text); label.TextAlignment = TextAlignment.Center; return label; }
    private static Border Stat(string label, string value) => new() { BorderThickness = new(1), CornerRadius = new(8), Padding = new(14, 12, 14, 12), BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"], Child = BackupViewFormatting.Label(value, label) };
    private static Grid Info(Symbol icon, string title, string description)
    {
        Grid row = new() { ColumnSpacing = 12, ColumnDefinitions = { new() { Width = GridLength.Auto }, new() { Width = new(1, GridUnitType.Star) } } };
        FontIcon symbol = BackupViewFormatting.Icon(icon, 20); symbol.VerticalAlignment = VerticalAlignment.Top; symbol.Margin = new(0, 2, 0, 0);
        row.Children.Add(symbol); var labels = BackupViewFormatting.Label(title, description); Grid.SetColumn(labels, 1); row.Children.Add(labels); return row;
    }
}
