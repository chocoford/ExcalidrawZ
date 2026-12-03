using ExcalidrawZ.App.Views;
using Microsoft.UI.Xaml.Controls;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private bool cloudSyncSetupOpen;

    private async Task ShowCloudSyncSetupAsync()
    {
        if (isDisposed || cloudSyncSetupOpen) return;
        cloudSyncSetupOpen = true;
        try
        {
            CloudSyncSetupView content = new()
            {
                Width = Math.Max(240, Math.Min(440, RootGrid.XamlRoot.Size.Width - 112)),
                MaxHeight = Math.Max(220, RootGrid.XamlRoot.Size.Height - 160),
            };
            ContentDialog dialog = new() { XamlRoot = RootGrid.XamlRoot, RequestedTheme = RootGrid.ActualTheme, Content = content };
            content.CloseRequested += (_, _) => dialog.Hide();
            // This is a setup preview only. No preference, account, folder or
            // synchronization service is changed by opening or selecting a provider.
            await dialog.ShowAsync();
        }
        finally { cloudSyncSetupOpen = false; }
    }
}
