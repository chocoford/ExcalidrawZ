using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private readonly CancellationTokenSource desktopUpdateLifetime = new();
    private DesktopUpdateService? desktopUpdates;

    private void InitializeDesktopUpdates()
    {
        desktopUpdates = DesktopUpdateService.ForCurrentInstallation();
        if (desktopUpdates is null) return;
        desktopUpdates.Changed += DesktopUpdates_Changed;
        SettingsViewControl.InitializeUpdates(desktopUpdates, CheckForDesktopUpdatesAsync, RestartToUpdateAsync);
        UpdateSidebarUpdateVisibility();
    }

    private Task CheckForDesktopUpdatesAsync() =>
        isDisposed || desktopUpdates is null
            ? Task.CompletedTask
            : desktopUpdates.CheckAndDownloadAsync(desktopUpdateLifetime.Token);

    private async Task RunAutomaticUpdateChecksAsync()
    {
        if (desktopUpdates is null) return;
        CancellationToken token = desktopUpdateLifetime.Token;
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(15), token);
            while (!token.IsCancellationRequested)
            {
                if (preferencesService.Preferences.AutomaticallyCheckForUpdates)
                    await CheckForDesktopUpdatesAsync();
                await Task.Delay(TimeSpan.FromHours(6), token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private void DesktopUpdates_Changed(object? sender, EventArgs args) => UpdateSidebarUpdateVisibility();

    private void UpdateSidebarUpdateVisibility()
    {
        if (isDisposed || desktopUpdates is not { } updates) return;
        bool showProgress = updates.ShowsDownloadProgress;
        SidebarUpdateButton.Visibility = ShellNavigationView.IsPaneOpen && updates.AvailableVersion is not null
            ? Visibility.Visible : Visibility.Collapsed;
        SidebarUpdateOutline.Visibility = showProgress ? Visibility.Collapsed : Visibility.Visible;
        SidebarUpdateActivity.Visibility = showProgress ? Visibility.Visible : Visibility.Collapsed;
        if (showProgress) SidebarUpdateActivity.Value = updates.DownloadPercent;
        SidebarUpdateActivity.IsActive = SidebarUpdateButton.Visibility == Visibility.Visible && showProgress;

        string label = updates.State == DesktopUpdateState.Ready ? AppText.Get("DesktopRestartToUpdate") : updates.StatusText;
        AutomationProperties.SetName(SidebarUpdateButton, label);
        SidebarUpdateToolTip.Content = label;
    }

    private async void SidebarUpdateButton_Click(object sender, RoutedEventArgs e) => await RestartToUpdateAsync();

    private async Task RestartToUpdateAsync()
    {
        if (isDisposed || isClosingAfterFlush || desktopUpdates is not { CanRequestUpdate: true } updates) return;
        string title = AppText.Get("DesktopRestartToUpdate");
        if (updates.State != DesktopUpdateState.VerificationFailed && DesktopUpdateService.HasOtherRunningInstances())
        {
            await ShowErrorDialogAsync(title, AppText.Get("DesktopUpdateCloseOtherWindows"));
            return;
        }

        try { await updates.RestartAsync(CloseWindowAfterSavingAsync, desktopUpdateLifetime.Token); }
        catch (OperationCanceledException) when (isDisposed) { }
        catch (Exception error)
        {
            if (!isDisposed) await RunMenuActionAsync(title, () => ShowErrorDialogAsync(title, error.Message));
            return;
        }

        if (updates.State == DesktopUpdateState.VerificationFailed && updates.AvailableVersion is { } version)
        {
            string failureTitle = AppText.Get("DesktopUpdateVerificationFailed");
            string message = AppText.Format("DesktopUpdateVerificationFailedMessage", version);
            await RunMenuActionAsync(failureTitle, () => ShowErrorDialogAsync(failureTitle, message));
        }
    }

    private void DisposeDesktopUpdates()
    {
        if (desktopUpdates is not null) desktopUpdates.Changed -= DesktopUpdates_Changed;
        desktopUpdateLifetime.Cancel();
        desktopUpdates?.Dispose();
        desktopUpdateLifetime.Dispose();
    }
}
