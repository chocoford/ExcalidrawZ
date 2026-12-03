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
        else SettingsViewportContent.Children.Add(Text("The library is not available. Reopen Settings to try again."));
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
        else SettingsContent.Children.Add(Text("The library is not available. Reopen Settings to try again."));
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
        string release = assembly.GetName().Version?.ToString(3) ?? "Unknown";
        string build = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? release;
        Row(version, "Version", "", Text(release, "SettingsCardValueStyle"));
        Row(version, "Build", "", Text(build, "SettingsCardValueStyle"));
        version.Children.Add(PolicyLinks());
        var developer = Section("Developer");
        Row(developer, "Chocoford", "", new HyperlinkButton { Content = "Website", NavigateUri = new Uri("https://excalidrawz.chocoford.com/") });
    }

    private static StackPanel PolicyLinks()
    {
        StackPanel links = new() { Spacing = 14, Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        links.Children.Add(new HyperlinkButton
        {
            Content = "Privacy policy", NavigateUri = new Uri("https://excalidrawz.chocoford.com/privacy/"),
            FontSize = 12, Padding = new(0),
        });
        links.Children.Add(new HyperlinkButton
        {
            Content = "Terms of use", NavigateUri = new Uri("https://excalidrawz.chocoford.com/terms/"),
            FontSize = 12, Padding = new(0),
        });
        return links;
    }
}
