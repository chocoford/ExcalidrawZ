using System.Globalization;
using System.Reflection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;

namespace ExcalidrawZ.App.Views;

public sealed partial class SettingsView
{
    private void BuildMedia()
    {
        BuildManagement("media");
    }

    private void BuildBackups()
    {
        if (CreateManagementPage is { } create) SettingsViewportContent.Children.Add(create("backups"));
        else SettingsViewportContent.Children.Add(Text(AppText.Get("TheLibraryIsNotAvailable_ee91f76")));
    }

    private void BuildSecurity()
    {
        BuildManagement("security");
    }

    private void BuildStorage()
    {
        BuildManagement("storage");
    }

    private void BuildFonts()
    {
        BuildManagement("fonts");
    }

    private void BuildManagement(string category)
    {
        if (CreateManagementPage is { } create) SettingsContent.Children.Add(create(category));
        else SettingsContent.Children.Add(Text(AppText.Get("TheLibraryIsNotAvailable_ee91f76")));
    }

    private void BuildAI()
    {
        BuildManagement("ai");
    }

    private void BuildAbout()
    {
        StackPanel identity = new() { Spacing = 0, HorizontalAlignment = HorizontalAlignment.Center };
        identity.Children.Add(new Image
        {
            Width = 128, Height = 128, Source = new BitmapImage(new Uri("ms-appx:///Assets/AppIcon.png")),
        });
        TextBlock appName = Text("ExcalidrawZ", "SettingsCardTitleStyle"); appName.FontSize = 16; appName.FontWeight = Microsoft.UI.Text.FontWeights.Bold; identity.Children.Add(appName);
        SettingsContent.Children.Add(identity);
        var version = Section("");
        Assembly assembly = typeof(SettingsView).Assembly;
        string release = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
            ?? assembly.GetName().Version?.ToString(3) ?? AppText.Get("Unavailable_ca18449");
        string build = Version.TryParse(assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version, out var fileVersion)
            && fileVersion.Revision >= 0 ? fileVersion.Revision.ToString(CultureInfo.InvariantCulture) : AppText.Get("Unavailable_ca18449");
        Row(version, AppText.Get("Version_dd16790"), "", Text(release, "SettingsCardValueStyle"));
        Row(version, AppText.Get("Build_bdd254b"), "", Text(build, "SettingsCardValueStyle"));
        version.Children.Add(PolicyLinks());
        var developer = Section(AppText.Get("Developer_3fb7b39"));
        Row(developer, AppText.Get("Chocoford_dc3a724"), "", new HyperlinkButton { Content = AppText.Get("Website_b5a229a"), NavigateUri = new Uri("https://excalidrawz.chocoford.com/") });
    }

    private static StackPanel PolicyLinks()
    {
        StackPanel links = new() { Spacing = 14, Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        links.Children.Add(new HyperlinkButton
        {
            Content = AppText.Get("PrivacyPolicy_ba445cf"), NavigateUri = new Uri("https://excalidrawz.chocoford.com/privacy/"),
            FontSize = 12, Padding = new(0),
        });
        links.Children.Add(new HyperlinkButton
        {
            Content = AppText.Get("TermsOfUse_8c45a48"), NavigateUri = new Uri("https://excalidrawz.chocoford.com/terms/"),
            FontSize = 12, Padding = new(0),
        });
        return links;
    }
}
