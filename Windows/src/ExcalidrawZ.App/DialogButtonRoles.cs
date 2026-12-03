using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ExcalidrawZ.App;

internal static class DialogButtonRoles
{
    internal static void Apply(ContentDialog dialog, bool destructive = false)
    {
        // DefaultButton also controls WinUI's accent styling. Cancel keeps a neutral
        // style; destructive confirmations have no default Enter action.
        dialog.DefaultButton = destructive ? ContentDialogButton.None : ContentDialogButton.Primary;
        dialog.PrimaryButtonStyle = (Style)Application.Current.Resources[destructive ? "DangerButtonStyle" : "AccentButtonStyle"];
        dialog.CloseButtonStyle = (Style)Application.Current.Resources["DefaultButtonStyle"];
    }
}
