#if DEBUG
using ExcalidrawZ.App.Views;
using ExcalidrawZ.Storage.Documents;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ExcalidrawZ.App.Diagnostics;

internal static partial class NativeParityCheck
{
    private static readonly string[] SecurityFileActions = ["Remove Lock", "Unlock"];
    private static async Task CheckSecurityManagementAsync(Grid root, SecuritySettingsView view, LockedLibraryFile file)
    {
        Check(!Descendants<Expander>(view).Any(), "Security must not expose the old always-present recovery key options.");
        var hello = Descendants<Button>(view).Single(button => Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(button) == "Unlock with Windows Hello");
        Check(!hello.IsEnabled, "System unlock must be disabled when Hello or the saved key is unavailable.");
        bool systemRequested = false, recoveryRequested = false;
        view.UnlockRequested += system => { systemRequested |= system; recoveryRequested |= !system; };
        view.SetSystemUnlockAvailable(true); await Layout(root);
        Invoke(Descendants<Button>(view).Single(button => Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(button) == "Unlock with Windows Hello"));
        Invoke(Descendants<HyperlinkButton>(view).Single(button => button.Content as string == "Use Recovery Key"));
        Check(systemRequested && recoveryRequested, "Hello and the manual recovery sheet must have distinct direct actions.");
        view.SetBusy(true); await Layout(root);
        Check(Descendants<Button>(view).All(button => !button.IsEnabled), "Management controls must be disabled while unlocking.");
        Check(Descendants<ProgressRing>(view).Any(ring => ring.IsActive), "Unlock must show its busy state inline.");
        view.SetBusy(false);
        var other = file with { File = file.File with { ItemId = Guid.NewGuid(), Name = "Another key", TrashEntryId = Guid.NewGuid() } };
        view.SetFiles([file with { IsUnlocked = true }, other]); await Layout(root);
        CheckButtonsInside(root, "Security / mixed lock states");
        Check(Descendants<TextBlock>(view).Any(label => label.Text.StartsWith("Temporarily unlocked", StringComparison.Ordinal)), "The list must show temporary unlock state.");
        var menus = Descendants<Button>(view).Where(button => button.Flyout is MenuFlyout).Select(button => (MenuFlyout)button.Flyout).ToArray();
        Check(menus.SelectMany(menu => menu.Items).OfType<MenuFlyoutItem>().Select(item => item.Text).Order().SequenceEqual(SecurityFileActions), "File menus must follow each file's actual state.");
        bool removed = false, unlocked = false;
        view.RemoveLockRequested += candidate => removed |= candidate.File.ItemId == file.File.ItemId;
        view.UnlockFileRequested += candidate => unlocked |= candidate.File.ItemId == other.File.ItemId;
        foreach (var item in menus.SelectMany(menu => menu.Items).OfType<MenuFlyoutItem>()) Invoke(item);
        Check(removed && unlocked, "Each file action must preserve its item identity.");
        view.SetError("Synthetic authentication failure"); await Layout(root);
        Check(Descendants<TextBlock>(view).Any(label => label.Text == "Synthetic authentication failure" && label.Visibility == Visibility.Visible), "Unlock errors must remain inline.");
        if (root.RequestedTheme == ElementTheme.Dark && root.Width == 800) await RenderSettingsPageAsync(root, "Settings-security-unlocked-dark.png");
        view.SetManagementUnlocked(false); await Layout(root);
        Check(!Descendants<TextBlock>(view).Any(label => label.Text == "Private drawing"), "Revoking a session must cover file details immediately.");

        LostRecoveryKeyView lost = new(2); root.Children.Clear(); root.Children.Add(lost); await WaitSettingsLoadedAsync(root, lost);
        Check(!lost.IsConfirmed, "Lost-key deletion requires explicit typed confirmation.");
        var input = Descendants<TextBox>(lost).Single(); input.Text = "delete"; Check(!lost.IsConfirmed, "The confirmation must match DELETE exactly.");
        input.Text = " DELETE "; Check(lost.IsConfirmed, "The explicit DELETE confirmation was not accepted.");
        lost.SetWorking(true); Check(!lost.IsConfirmed && !input.IsEnabled, "Deletion cannot be submitted a second time while busy.");
        lost.SetWorking(false); lost.SetCount(0); input.Text = "DELETE"; Check(!lost.IsConfirmed, "Empty destructive resets must be disabled.");
        lost.SetCount(0, 2); input.Text = "DELETE"; Check(lost.IsConfirmed, "Interrupted backup cleanup must remain retryable after drawing deletion.");
        lost.SetCount(2, 3); await Layout(root);
        if (root.RequestedTheme == ElementTheme.Dark && root.Width == 800) await RenderSettingsPageAsync(root, "Settings-security-lost-key-dark.png");

        RecoveryKeySetupView reset = new("EDZ2-0000-0000-0000-0000-0000-0000-0000-0000", 2);
        root.Children.Clear(); root.Children.Add(reset); await WaitSettingsLoadedAsync(root, reset);
        Check(!reset.IsConfirmed, "A new Recovery Key cannot be applied before the user confirms saving it.");
        Descendants<CheckBox>(reset).Single().IsChecked = true; Check(reset.IsConfirmed, "Saved-key confirmation must enable reset.");
        bool copied = false, saved = false; reset.CopyRequested += () => copied = true; reset.SaveRequested += () => saved = true;
        Invoke(Descendants<Button>(reset).Single(button => Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(button) == "Copy Recovery Key"));
        Check(copied, "Recovery Key copy must be a direct action.");
        Invoke(Descendants<Button>(reset).Single(button => Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(button) == "Save Recovery Key"));
        Check(saved, "Recovery Key file export must be a direct action.");
        reset.SetWorking(true);
        var resetActions = Descendants<Button>(reset).Where(button => Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(button) is "Close" or "Copy Recovery Key" or "Save Recovery Key").ToArray();
        Check(resetActions.Length == 3 && resetActions.All(button => !button.IsEnabled) && !Descendants<CheckBox>(reset).Single().IsEnabled, "Key reset must disable close, copy, save and confirmation during the update.");
        reset.SetWorking(false); reset.SetError("Synthetic reset error"); await Layout(root);
        Check(Descendants<InfoBar>(reset).Single().IsOpen, "Reset failures must stay visible inside the sheet.");
        CheckButtonsInside(root, "Security / Recovery Key reset");
        if (root.RequestedTheme == ElementTheme.Dark && root.Width == 800) await RenderSettingsPageAsync(root, "Settings-security-reset-key-dark.png");
        await CheckSecurityDialogRolesAsync(root);
        await CheckSystemFirstUnlockAsync(root);
    }
}
#endif
