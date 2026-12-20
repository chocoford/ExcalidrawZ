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
        DesktopUpdates_Changed(this, EventArgs.Empty);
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

    private void DesktopUpdates_Changed(object? sender, EventArgs args)
    {
        bool ready = desktopUpdates?.State == DesktopUpdateState.Ready;
        SettingsUpdateBadge.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetHelpText(SettingsButton, ready ? AppText.Get("DesktopUpdateAvailable") : "");
    }

    private async Task RestartToUpdateAsync()
    {
        if (isDisposed || desktopUpdates is not { State: DesktopUpdateState.Ready } updates) return;
        string title = AppText.Get("DesktopRestartToUpdate");
        if (DesktopUpdateService.HasOtherRunningInstances())
        {
            await ShowErrorDialogAsync(title, AppText.Get("DesktopUpdateCloseOtherWindows"));
            return;
        }

        await RunMenuActionAsync(title, () => CloseWindowAfterSavingAsync(() =>
        {
            if (DesktopUpdateService.HasOtherRunningInstances())
                throw new InvalidOperationException(AppText.Get("DesktopUpdateCloseOtherWindows"));
            updates.ApplyAfterExit();
        }));
    }

    private void DisposeDesktopUpdates()
    {
        if (desktopUpdates is not null) desktopUpdates.Changed -= DesktopUpdates_Changed;
        desktopUpdateLifetime.Cancel();
        desktopUpdateLifetime.Dispose();
    }
}
