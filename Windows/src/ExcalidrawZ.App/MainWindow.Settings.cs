using ExcalidrawZ.Canvas.Bridge;
using ExcalidrawZ.App.Views;
using Microsoft.UI.Xaml;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private void SettingsPage_ThemeChanged(object? sender, ThemeChangedEventArgs e)
    {
        selectedTheme = e.Theme;
        RootGrid.RequestedTheme = e.Theme switch
        {
            "light" => ElementTheme.Light,
            "dark" => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };

        SyncCanvasTheme();
        QueueMissingFileCovers(resetForTheme: true);
    }

    private void RootGrid_ActualThemeChanged(FrameworkElement sender, object args)
    {
        UpdateTipModalChromeTheme();
        if (selectedTheme == "system")
        {
            SyncCanvasTheme();
            QueueMissingFileCovers(resetForTheme: true);
        }
    }

    private void SyncCanvasTheme()
    {
        if (canvasHost is null || !ViewModel.IsCanvasReady)
        {
            return;
        }

        canvasHost.Send(BridgeMessage.Create(
            BridgeEvents.SetTheme,
            new { theme = GetEffectiveTheme() }));
    }

    private string GetEffectiveTheme() => selectedTheme switch
    {
        "light" => "light",
        "dark" => "dark",
        _ => RootGrid.ActualTheme == ElementTheme.Dark ? "dark" : "light",
    };
}
