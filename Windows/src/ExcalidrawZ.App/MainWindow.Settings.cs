using ExcalidrawZ.Canvas.Bridge;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private void ThemeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not ComboBox { SelectedItem: ComboBoxItem { Tag: string theme } })
        {
            return;
        }

        selectedTheme = theme;
        RootGrid.RequestedTheme = theme switch
        {
            "light" => ElementTheme.Light,
            "dark" => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };

        SyncCanvasTheme();
    }

    private void RootGrid_ActualThemeChanged(FrameworkElement sender, object args)
    {
        if (selectedTheme == "system")
        {
            SyncCanvasTheme();
        }
    }

    private void SyncCanvasTheme()
    {
        if (canvasHost is null || !ViewModel.IsCanvasReady)
        {
            return;
        }

        string effectiveTheme = selectedTheme switch
        {
            "light" => "light",
            "dark" => "dark",
            _ => RootGrid.ActualTheme == ElementTheme.Dark ? "dark" : "light",
        };

        canvasHost.Send(BridgeMessage.Create(
            BridgeEvents.SetTheme,
            new { theme = effectiveTheme }));
    }
}
