using ExcalidrawZ.Storage.Cloud;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace ExcalidrawZ.App.Views;

public sealed partial class CloudSyncStatusView : UserControl
{
    public static readonly DependencyProperty StatusProperty = DependencyProperty.Register(nameof(Status), typeof(CloudSyncProgress), typeof(CloudSyncStatusView), new PropertyMetadata(null, Changed));
    public static readonly DependencyProperty ShowTextProperty = DependencyProperty.Register(nameof(ShowText), typeof(bool), typeof(CloudSyncStatusView), new PropertyMetadata(false, Changed));
    public static readonly DependencyProperty ShowSyncedProperty = DependencyProperty.Register(nameof(ShowSynced), typeof(bool), typeof(CloudSyncStatusView), new PropertyMetadata(false, Changed));
    public CloudSyncProgress? Status { get => (CloudSyncProgress?)GetValue(StatusProperty); set => SetValue(StatusProperty, value); }
    public bool ShowText { get => (bool)GetValue(ShowTextProperty); set => SetValue(ShowTextProperty, value); }
    public bool ShowSynced { get => (bool)GetValue(ShowSyncedProperty); set => SetValue(ShowSyncedProperty, value); }

    public CloudSyncStatusView() { InitializeComponent(); ActualThemeChanged += (_, _) => Refresh(); Refresh(); }
    private static void Changed(DependencyObject sender, DependencyPropertyChangedEventArgs args) => ((CloudSyncStatusView)sender).Refresh();
    private void Refresh()
    {
        if (Surface is null) return;
        bool visible = Status is { } status && (status.Phase != CloudSyncPhase.Synced || ShowSynced);
        Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        Surface.Visibility = Visibility;
        Activity.IsActive = visible && Status!.IsActive;
        Activity.Visibility = Activity.IsActive ? Visibility.Visible : Visibility.Collapsed;
        StateIcon.Visibility = Activity.IsActive ? Visibility.Collapsed : Visibility.Visible;
        if (!visible) return;
        string text = Status!.Phase switch
        {
            CloudSyncPhase.Queued => Status.Direction == CloudSyncDirection.Download ? AppText.Get("WaitingToDownload_1573e61") : AppText.Get("WaitingToUpload_a8431b7"),
            CloudSyncPhase.Checking => AppText.Get("CheckingCloudFiles_54a80d5"),
            CloudSyncPhase.Downloading => AppText.Get("Downloading_a778d34"),
            CloudSyncPhase.Uploading => AppText.Get("Uploading_5ce44dd"),
            CloudSyncPhase.Processing => AppText.Get("SyncingChanges_02211c6"),
            CloudSyncPhase.Conflict => AppText.Get("ConflictCopiesSaved_c556fe8"),
            CloudSyncPhase.Offline => AppText.Get("WaitingForConnection_28ee760"),
            CloudSyncPhase.Failed => AppText.Get("SyncFailed_abf3e80"),
            _ => AppText.Get("UpToDate_ce29b7f"),
        };
        StateIcon.Glyph = Status.Phase switch
        {
            CloudSyncPhase.Queued => Status.Direction == CloudSyncDirection.Download ? "\uEBD3" : "\uE898",
            CloudSyncPhase.Offline => "\uEB55",
            CloudSyncPhase.Failed or CloudSyncPhase.Conflict => "\uE7BA",
            _ => "\uE73E",
        };
        string color = Status.Phase switch
        {
            CloudSyncPhase.Failed => "SystemFillColorCriticalBrush",
            CloudSyncPhase.Conflict => "SystemFillColorCautionBrush",
            CloudSyncPhase.Synced => "SystemFillColorSuccessBrush",
            _ => "TextFillColorSecondaryBrush",
        };
        var brush = (Brush)Application.Current.Resources[color];
        StateIcon.Foreground = brush; StateLabel.Foreground = brush;
        StateLabel.Text = text; StateLabel.Visibility = ShowText ? Visibility.Visible : Visibility.Collapsed;
        string detail = Status.Message is { Length: > 0 } message ? text + "\n" + message : text;
        if (Status.RelativePath is { Length: > 0 } path) detail += "\n" + path;
        ToolTipService.SetToolTip(this, detail); AutomationProperties.SetName(this, detail);
    }
}
