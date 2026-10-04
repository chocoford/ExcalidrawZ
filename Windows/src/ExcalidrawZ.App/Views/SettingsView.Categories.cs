using System.Reflection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;

namespace ExcalidrawZ.App.Views;

public sealed partial class SettingsView
{
    private void BuildMedia()
    {
        var media = Section("Media library");
        Unavailable(media, "Media browsing and cleanup are not available on Windows yet. Images remain embedded in their drawing files.");
        Row(media, "Images", "Browse images across drawings and inspect their size, format, and source file.",
            Command("Clean up unused media", null, "\uE74D"));
    }

    private void BuildBackups()
    {
        var backups = Section("Library backups");
        Unavailable(backups, "Library backup management is not available on Windows yet.");
        Row(backups, "Backup records", "Browse backups by date, then select a folder or drawing.");
        Row(backups, "Export backup", "", Command("Export", null, "\uE898"));
        Row(backups, "Backup location", "", Command("Show in File Explorer", null, "\uE838"));
        Row(backups, "Delete backup", "", Command("Delete", null, "\uE74D"));
    }

    private void BuildSecurity()
    {
        var locked = Section("Locked content");
        Unavailable(locked, "File locking and recovery keys are not available on Windows yet.");
        Row(locked, "Locked files", "Manage locked drawings and temporarily unlocked files.",
            Command("Unlock", null, "\uE785"));
        Row(locked, "Lock unlocked files", "", Command("Lock", null, "\uE72E"));
        var recovery = Section("Recovery key");
        Row(recovery, "Use recovery key", "", Command("Enter recovery key", null, "\uE192"));
        Row(recovery, "Reset recovery key", "", Command("Reset recovery key", null));
        Row(recovery, "Lost recovery key", "Resetting locked content permanently deletes the affected files.",
            Command("Reset locked content", null));
    }

    private void BuildStorage()
    {
        var accounts = Section("Connected accounts");
        Unavailable(accounts, "Cloud account connections are not available on Windows yet.");
        Row(accounts, "No connected accounts", "Connected cloud storage accounts appear here.");
        accounts.Children.Add(Text("Disconnecting an account removes its connection from this app. Files stored with the provider are not deleted."));
    }

    private void BuildFonts()
    {
        var fonts = Section("Added fonts");
        Unavailable(fonts, "Adding system fonts to the canvas is not available on Windows yet.");
        Row(fonts, "No added fonts", "The canvas continues to use its bundled fonts.");
        StackPanel commands = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
        commands.SizeChanged += (_, args) => commands.Orientation =
            args.NewSize.Width < 400 ? Orientation.Vertical : Orientation.Horizontal;
        commands.Children.Add(Command("Windows font settings", () =>
        {
            _ = Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:fonts"));
        }, "\uE8D2"));
        commands.Children.Add(IconCommand("Remove selected fonts", "\uE738", null));
        commands.Children.Add(IconCommand("Add fonts", "\uE710", null));
        fonts.Children.Add(commands);
    }

    private void BuildAI()
    {
        var availability = Section("AI");
        Unavailable(availability, "AI accounts, credits, and the MCP server are not available in this Windows build.");
        Row(availability, "Enable AI", "AI chat can read, explain, and edit your canvas.", DisabledToggle());
        TabView tabs = new() { IsAddTabButtonVisible = false };
        StackPanel usage = new() { Spacing = 6 };
        Row(usage, "Credits", "Usage and credit balance will appear after connecting an AI account.");
        Row(usage, "Activity", "Recent requests and credit transactions.");
        Row(usage, "Account", "", Command("Manage credits", null));
        StackPanel settings = new() { Spacing = 6 };
        Row(settings, "Default model", "", Choice([("none", "Not connected")], "none"));
        Row(settings, "MCP server", "", DisabledToggle());
        Row(settings, "Service mode", "", Choice([("basic", "Basic"), ("optimized", "Optimized")], "basic"));
        Row(settings, "ReadMe", "", Command("Edit", null, "\uE70F"));
        Row(settings, "Status", "Unavailable", Command("How to connect", null));
        Row(settings, "AI account provider", "Not connected");
        Row(settings, "Account ID", "Not connected", Command("Copy", null, "\uE8C8"));
        StackPanel information = new() { Spacing = 6 };
        Row(information, "AI chat", "Ask questions about drawings and request canvas edits.");
        Row(information, "MCP", "Connect an assistant to work with drawings through ExcalidrawZ.");
        information.Children.Add(PolicyLinks());
        foreach (var tab in new[] { ("Usage", usage), ("Settings", settings), ("Information", information) })
        {
            tabs.TabItems.Add(new TabViewItem { Header = tab.Item1, IsClosable = false, Content = tab.Item2 });
        }
        SettingsContent.Children.Add(tabs);
    }

    private void BuildAbout()
    {
        StackPanel identity = new() { Spacing = 12, HorizontalAlignment = HorizontalAlignment.Center };
        identity.Children.Add(new Image
        {
            Width = 96, Height = 96, Source = new BitmapImage(new Uri("ms-appx:///Assets/AppIcon.png")),
        });
        identity.Children.Add(Text("ExcalidrawZ", "SettingsCardTitleStyle"));
        SettingsContent.Children.Add(identity);
        var version = Section("Version");
        Assembly assembly = typeof(SettingsView).Assembly;
        string release = assembly.GetName().Version?.ToString(3) ?? "Unknown";
        string build = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? release;
        Row(version, "Version", release);
        Row(version, "Build", build);
        var developer = Section("Developer");
        Row(developer, "Chocoford", "");
        developer.Children.Add(new HyperlinkButton
        {
            Content = "ExcalidrawZ website", NavigateUri = new Uri("https://excalidrawz.chocoford.com/"),
        });
        developer.Children.Add(PolicyLinks());
    }

    private static StackPanel PolicyLinks()
    {
        StackPanel links = new() { Spacing = 4 };
        links.Children.Add(new HyperlinkButton
        {
            Content = "Privacy policy", NavigateUri = new Uri("https://excalidrawz.chocoford.com/privacy/"),
        });
        links.Children.Add(new HyperlinkButton
        {
            Content = "Terms of use", NavigateUri = new Uri("https://excalidrawz.chocoford.com/terms/"),
        });
        return links;
    }
}
