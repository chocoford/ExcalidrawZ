using ExcalidrawZ.App.Views;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private FontsSettingsView CreateFontSettings()
    {
        return new(SystemFontCatalog.Families(), preferencesService.Preferences.AddedFonts,
            async selected =>
            {
                string[] previous = preferencesService.Preferences.AddedFonts;
                preferencesService.Preferences.AddedFonts = selected.ToArray(); await preferencesService.SaveAsync();
                if (preferencesService.ErrorMessage is { } error) { preferencesService.Preferences.AddedFonts = previous; throw new IOException(error); }
            }, async () => { await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:fonts")); });
    }
}
