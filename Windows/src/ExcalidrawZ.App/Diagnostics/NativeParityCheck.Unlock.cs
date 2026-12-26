#if DEBUG
using ExcalidrawZ.App.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ExcalidrawZ.App.Diagnostics;

internal static partial class NativeParityCheck
{
    private static async Task CheckSystemFirstUnlockAsync(Grid root)
    {
        LockedDrawingUnlockView canvasGate = new(); root.Children.Clear(); root.Children.Add(canvasGate); await WaitSettingsLoadedAsync(root, canvasGate);
        Check(!Descendants<PasswordBox>(canvasGate).Any(), "The locked canvas must not start with a recovery-key form.");
        Check(Equals(canvasGate.SystemUnlock.Style, Application.Current.Resources["AccentButtonStyle"]) && !Equals(canvasGate.Recovery.Style, Application.Current.Resources["AccentButtonStyle"]), "System unlock must be primary and manual recovery secondary.");
        CheckButtonsInside(root, "Locked canvas");
        if (root.RequestedTheme == ElementTheme.Dark && root.Width == 800) await RenderSettingsPageAsync(root, "Security-canvas-unlock-dark.png");

        ContentUnlockView view = new("Unlock drawing", "Unlock this drawing to continue.", systemAvailable: true, recoveryOnly: false);
        root.Children.Clear(); root.Children.Add(view); await WaitSettingsLoadedAsync(root, view);
        Check(!view.UsesRecoveryKey && view.CanUnlock, "System unlock must be enabled without entering a recovery key.");
        var password = Descendants<PasswordBox>(view).Single();
        Check(password.ActualWidth == 0, "The recovery-key input must be collapsed before the user chooses recovery.");
        Invoke(Descendants<HyperlinkButton>(view).Single(button => Equals(button.Content, "Use Recovery Key"))); await Layout(root);
        Check(view.UsesRecoveryKey && !view.CanUnlock && password.ActualWidth > 0, "Only explicit recovery selection should expose the key input.");
        password.Password = "EDZ2-test"; Check(view.CanUnlock, "Recovery input must enable its explicit confirmation.");
        Invoke(Descendants<HyperlinkButton>(view).Single(button => Equals(button.Content, "Back to Windows Hello"))); await Layout(root);
        Check(!view.UsesRecoveryKey && view.CanUnlock, "Users must be able to return to system unlock.");
        view.SetWorking(true); Check(!view.CanUnlock, "Unlock actions must be disabled while authentication is running.");
        view.SetWorking(false); view.SetSystemUnavailable("No saved key on this device"); await Layout(root);
        Check(view.UsesRecoveryKey && Descendants<TextBlock>(view).Any(label => label.Text == "No saved key on this device"), "Unavailable system unlock must explain why recovery is needed.");
        if (root.RequestedTheme != ElementTheme.Dark || root.Width != 800) return;

        root.Children.Clear(); ContentUnlockView modal = new("Unlock drawing", "Unlock this drawing to continue.", systemAvailable: true, recoveryOnly: false);
        ContentDialog dialog = modal.CreateDialog(root.XamlRoot, root.RequestedTheme); var shown = dialog.ShowAsync();
        try
        {
            await Task.Delay(300); await Layout(root);
            var primary = Descendants<Button>(dialog).Single(button => button.Name == "PrimaryButton");
            Check(primary.IsEnabled && !modal.UsesRecoveryKey && dialog.DefaultButton == ContentDialogButton.Primary, "The native unlock dialog must start with system authentication as its default action.");
            await RenderNativeVisualAsync(dialog, "Security-system-unlock-dialog-dark.png");
            modal.ShowRecoveryKey(); await Layout(root);
            Check(!primary.IsEnabled && modal.UsesRecoveryKey, "Manual recovery must require a key before submission.");
            await RenderNativeVisualAsync(dialog, "Security-recovery-fallback-dialog-dark.png");
        }
        finally { dialog.Hide(); await shown; }
    }
}
#endif
