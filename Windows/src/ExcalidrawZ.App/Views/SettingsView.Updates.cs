using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace ExcalidrawZ.App.Views;

public sealed partial class SettingsView
{
    private DesktopUpdateService? desktopUpdates;
    private Func<Task>? checkForUpdate;
    private Func<Task>? restartToUpdate;
    private InfoBar? updateNotice;
    private TextBlock? updateStatus;
    private Button? updateAction;

    internal void InitializeUpdates(DesktopUpdateService updates, Func<Task> check, Func<Task> restart)
    {
        desktopUpdates = updates;
        checkForUpdate = check;
        restartToUpdate = restart;
        updates.Changed += DesktopUpdates_Changed;
    }

    private void BuildUpdateNotice()
    {
        if (desktopUpdates is null) return;
        Button restart = new() { Content = AppText.Get("DesktopRestartToUpdate") };
        restart.Click += async (_, _) => await restartToUpdate!();
        updateNotice = new InfoBar
        {
            Title = AppText.Get("DesktopUpdateAvailable"),
            IsClosable = false,
            ActionButton = restart,
        };
        SettingsContent.Children.Add(updateNotice);
        DesktopUpdates_Changed(this, EventArgs.Empty);
    }

    private void BuildUpdateSettings()
    {
        var section = Section(AppText.Get("Updates_22e2bad"));
        string automatic = AppText.Get("AutomaticallyCheckForUpdates_409e6a1");
        string check = AppText.Get("CheckForUpdates_f26f327");
        if (desktopUpdates is null)
        {
            Row(section, automatic, AppText.Get(NativeDocumentRegistration.HasPackageIdentity()
                ? "DesktopStoreManagesUpdates" : "AutomaticUpdatesAreNotAvailable_7b7504a"), DisabledToggle());
            Row(section, check, "", Command(check, null, "\uE72C"));
            return;
        }

        ToggleSwitch toggle = new() { IsOn = Preferences.AutomaticallyCheckForUpdates };
        toggle.Toggled += (_, _) =>
        {
            Preferences.AutomaticallyCheckForUpdates = toggle.IsOn;
            SavePreferences();
            if (toggle.IsOn) _ = checkForUpdate!();
        };
        Row(section, automatic, "", toggle);
        updateAction = new Button();
        updateAction.Click += async (_, _) =>
        {
            if (desktopUpdates.State == DesktopUpdateState.Ready) await restartToUpdate!();
            else await checkForUpdate!();
        };
        Row(section, check, "", updateAction);
        updateStatus = Text("");
        AutomationProperties.SetLiveSetting(updateStatus, AutomationLiveSetting.Polite);
        section.Children.Add(updateStatus);
        DesktopUpdates_Changed(this, EventArgs.Empty);
    }

    private void DesktopUpdates_Changed(object? sender, EventArgs args)
    {
        if (isDisposed || desktopUpdates is null) return;
        string readyMessage = desktopUpdates.ReadyVersion is { } version
            ? AppText.Format("DesktopUpdateReadyVersion", version)
            : "";
        if (updateNotice is not null)
        {
            updateNotice.Message = readyMessage;
            updateNotice.IsOpen = desktopUpdates.State == DesktopUpdateState.Ready;
        }
        if (updateAction is null || updateStatus is null) return;
        updateAction.Content = AppText.Get(desktopUpdates.State == DesktopUpdateState.Ready
            ? "DesktopRestartToUpdate" : "CheckForUpdates_f26f327");
        updateAction.IsEnabled = !desktopUpdates.IsBusy;
        updateStatus.Text = desktopUpdates.State switch
        {
            DesktopUpdateState.Checking => AppText.Get("DesktopUpdateChecking"),
            DesktopUpdateState.Downloading => AppText.Get("DesktopUpdateDownloading"),
            DesktopUpdateState.Current => AppText.Get("DesktopUpdateCurrent"),
            DesktopUpdateState.Ready => readyMessage,
            DesktopUpdateState.Failed => AppText.Get("DesktopUpdateFailed"),
            _ => "",
        };
        updateStatus.Visibility = updateStatus.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}
