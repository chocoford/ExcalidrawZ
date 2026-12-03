#if DEBUG
using ExcalidrawZ.App.Views;
using ExcalidrawZ.Domain.Documents;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace ExcalidrawZ.App.Diagnostics;

internal static partial class NativeParityCheck
{
    private static async Task CheckSecurityDialogRolesAsync(Grid root)
    {
        const string key = "EDZ2-000G-40R4-0M30-E209-185G-R38E-1W81-24GK";
        string text = RecoveryKeyExport.CreateText(key);
        string exportedKey = text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Single(line => line.StartsWith("EDZ2-", StringComparison.Ordinal));
        Check(LockedContentEnvelope.ParseRecoveryKey(exportedKey).AsSpan().SequenceEqual(LockedContentEnvelope.ParseRecoveryKey(key)), "The exported text must contain the complete usable recovery key.");
        if (root.Width != 800) return;

        root.Children.Clear();
        RecoveryKeySetupView setup = new(key, null);
        ContentDialog dialog = setup.CreateDialog(root.XamlRoot, root.RequestedTheme);
        setup.ConfirmationChanged += () => dialog.IsPrimaryButtonEnabled = setup.IsConfirmed;
        var shown = dialog.ShowAsync();
        try
        {
            await Layout(root); await Task.Delay(100); await Layout(root);
            Button confirm = Descendants<Button>(dialog).Single(button => button.Name == "PrimaryButton");
            Button cancel = Descendants<Button>(dialog).Single(button => button.Name == "CloseButton" && Equals(button.Content, dialog.CloseButtonText));
            Check(!confirm.IsEnabled && cancel.IsEnabled, "Save-key confirmation must be required without disabling Cancel.");
            Check(Equals(cancel.Style, Application.Current.Resources["DefaultButtonStyle"]), "Cancel must remain neutral even while confirmation is disabled.");
            if (root.RequestedTheme == ElementTheme.Dark)
            {
                await Task.Delay(300); await RenderNativeVisualAsync(dialog, "Security-save-key-unconfirmed-dark.png");
            }
            Descendants<CheckBox>(setup).Single().IsChecked = true; await Layout(root);
            Check(confirm.IsEnabled && dialog.DefaultButton == ContentDialogButton.Primary, "Continue must become the affirmative default after confirming the saved key.");
            Check(Equals(confirm.Style, Application.Current.Resources["AccentButtonStyle"]) && Equals(cancel.Style, Application.Current.Resources["DefaultButtonStyle"]), "The rendered confirmation must be accented while Cancel keeps the neutral native style.");
            Check(confirm.Background is SolidColorBrush accent && cancel.Background is SolidColorBrush neutral && accent.Color != neutral.Color, "Confirm and Cancel must not share the accent background.");
            if (root.RequestedTheme == ElementTheme.Dark && root.Width == 800) await RenderNativeVisualAsync(dialog, "Security-save-key-dialog-dark.png");
        }
        finally { dialog.Hide(); await shown; }

        ContentDialog destructive = new() { XamlRoot = root.XamlRoot, RequestedTheme = root.RequestedTheme, Title = "Delete locked content?", Content = "Synthetic deletion confirmation", PrimaryButtonText = "Delete", CloseButtonText = "Cancel" };
        DialogButtonRoles.Apply(destructive, destructive: true);
        var deletionShown = destructive.ShowAsync();
        try
        {
            await Layout(root); await Task.Delay(100); await Layout(root);
            Button danger = Descendants<Button>(destructive).Single(button => button.Name == "PrimaryButton");
            Button cancel = Descendants<Button>(destructive).Single(button => button.Name == "CloseButton" && Equals(button.Content, destructive.CloseButtonText));
            Check(destructive.DefaultButton == ContentDialogButton.None && Equals(danger.Style, Application.Current.Resources["DangerButtonStyle"]) && Equals(cancel.Style, Application.Current.Resources["DefaultButtonStyle"]), "Destructive dialogs must use Danger + neutral Cancel with no default Enter action.");
            Check(danger.Background is SolidColorBrush red && cancel.Background is SolidColorBrush neutral && red.Color != neutral.Color, "The rendered destructive role must remain distinct from Cancel.");
            if (root.RequestedTheme == ElementTheme.Dark && root.Width == 800) await RenderNativeVisualAsync(destructive, "Security-danger-dialog-dark.png");
        }
        finally { destructive.Hide(); await deletionShown; }
    }
}
#endif
