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
    private TextBlock? updateStatus;
    private Button? updateAction;

    internal void InitializeUpdates(DesktopUpdateService updates, Func<Task> check, Func<Task> restart)
    {
        desktopUpdates = updates;
        checkForUpdate = check;
        restartToUpdate = restart;
        updates.Changed += DesktopUpdates_Changed;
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
            if (desktopUpdates.CanRequestUpdate) await restartToUpdate!();
            else await checkForUpdate!();
        };
        updateStatus = Text("");
        AutomationProperties.SetLiveSetting(updateStatus, AutomationLiveSetting.Polite);
        Row(section, check, "", updateAction, detailAccessory: updateStatus);
        DesktopUpdates_Changed(this, EventArgs.Empty);
    }

    private void DesktopUpdates_Changed(object? sender, EventArgs args)
    {
        if (isDisposed || desktopUpdates is null || updateAction is null || updateStatus is null) return;
        string action = AppText.Get(desktopUpdates.AvailableVersion is null ? "CheckForUpdates_f26f327" : desktopUpdates.State switch
        {
            DesktopUpdateState.VerificationFailed => "Details_45989de",
            DesktopUpdateState.Failed => "TryAgain_d8b8392",
            _ => "DesktopRestartToUpdate",
        });
        updateAction.Content = action;
        AutomationProperties.SetName(updateAction, action);
        updateAction.IsEnabled = desktopUpdates.CanRequestUpdate || !desktopUpdates.IsBusy;
        updateStatus.Text = desktopUpdates.StatusText;
        updateStatus.Visibility = updateStatus.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}
