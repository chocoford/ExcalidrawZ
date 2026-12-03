using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace ExcalidrawZ.App.Views;

public sealed partial class SettingsView
{
    private static T Resource<T>(string key) => (T)Application.Current.Resources[key];

    private static TextBlock Text(string text, string style = "SettingsCardDescriptionStyle") =>
        new() { Text = text, Style = Resource<Style>(style), TextWrapping = TextWrapping.Wrap };

    private static StackPanel Caption(string title, string description)
    {
        StackPanel panel = new() { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(Text(title, "SettingsCardTitleStyle"));
        if (description.Length > 0) panel.Children.Add(Text(description));
        return panel;
    }

    private StackPanel Section(string title)
    {
        StackPanel section = new() { Spacing = 6 };
        if (title.Length > 0) section.Children.Add(Text(title, "SettingsSectionHeaderStyle"));
        SettingsContent.Children.Add(section);
        return section;
    }

    private static void Row(StackPanel section, string title, string description, FrameworkElement? control = null)
    {
        var group = section.Children.OfType<SettingsFormGroup>().FirstOrDefault();
        if (group is null)
        {
            group = new(); section.Children.Add(group);
        }
        group.Add(SettingsFormLayout.Row(title, description, control));
    }

    private static ComboBox Choice(
        (string Id, string Label)[] options, string selected, Action<string>? changed = null)
    {
        ComboBox combo = new() { MinWidth = 160, HorizontalAlignment = HorizontalAlignment.Right };
        foreach (var option in options)
        {
            ComboBoxItem item = new() { Content = option.Label, Tag = option.Id };
            combo.Items.Add(item);
            if (option.Id == selected) combo.SelectedItem = item;
        }
        if (changed is null) combo.IsEnabled = false;
        else combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is ComboBoxItem { Tag: string id }) changed(id);
        };
        return combo;
    }

    private static Button Command(string title, Action? action, string? glyph = null)
    {
        Button button = new() { IsEnabled = action is not null };
        StackPanel content = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (glyph is not null) content.Children.Add(new FontIcon { Glyph = glyph, FontSize = 16 });
        content.Children.Add(new TextBlock { Text = title });
        button.Content = content;
        if (action is not null) button.Click += (_, _) => action();
        return button;
    }

    private static Button IconCommand(string title, string glyph, Action? action)
    {
        Button button = new()
        {
            Width = 36, Height = 36, Padding = new Thickness(8), IsEnabled = action is not null,
            Content = new FontIcon { Glyph = glyph, FontSize = 16 },
        };
        AutomationProperties.SetName(button, title);
        ToolTipService.SetToolTip(button, title);
        if (action is not null) button.Click += (_, _) => action();
        return button;
    }

    private static void Unavailable(StackPanel section, string message)
    {
        section.Children.Add(new InfoBar
        {
            Severity = InfoBarSeverity.Informational, IsOpen = true, IsClosable = false,
            Message = message,
        });
    }

    private static ToggleSwitch DisabledToggle() => new() { IsEnabled = false, IsOn = false };

    private static RadioButtons AppearanceChoice(string selected, Action<string> changed)
    {
        string[] ids = ["light", "dark", "system"];
        RadioButtons choice = new() { ItemsSource = new[] { "Light", "Dark", "Automatic" }, MaxColumns = 3, SelectedIndex = Array.IndexOf(ids, selected) };
        choice.SelectionChanged += (_, _) => { if (choice.SelectedIndex >= 0) changed(ids[choice.SelectedIndex]); };
        return choice;
    }

    private void BuildGeneral()
    {
        var appearance = Section("Appearance");
        Row(appearance, "App appearance", "", AppearanceChoice(Preferences.AppTheme, value =>
        {
            Preferences.AppTheme = value;
            SavePreferences();
        }));
        Row(appearance, "Excalidraw appearance", "", AppearanceChoice(Preferences.CanvasTheme, value =>
        {
            Preferences.CanvasTheme = value;
            SavePreferences();
        }));

        var shortcuts = Section("Keyboard shortcuts");
        string ShortcutLabel()
        {
            if (!Preferences.AnnotationShortcutEnabled) return "Record shortcut";
            List<string> parts = []; uint flags = Preferences.AnnotationShortcutModifiers;
            if ((flags & 2) != 0) parts.Add("Ctrl"); if ((flags & 1) != 0) parts.Add("Alt"); if ((flags & 4) != 0) parts.Add("Shift"); if ((flags & 8) != 0) parts.Add("Win");
            parts.Add(((Windows.System.VirtualKey)Preferences.AnnotationShortcutKey).ToString()); return string.Join(" + ", parts);
        }
        StackPanel shortcut = new() { Orientation = Orientation.Horizontal, Spacing = 4 };
        Button recordShortcut = new() { Content = ShortcutLabel() };
        recordShortcut.Click += async (_, _) => { if (RecordAnnotationShortcut is { } record) { await record(); recordShortcut.Content = ShortcutLabel(); } };
        shortcut.Children.Add(recordShortcut); shortcut.Children.Add(IconCommand("Disable screen annotation shortcut", "\uE711", () => { Preferences.AnnotationShortcutEnabled = false; SavePreferences(); recordShortcut.Content = ShortcutLabel(); }));
        Row(shortcuts, "Screen annotation", "", shortcut);
        var folders = Section("");
        Row(folders, "Folder structure", "", Choice([("disclosure", "Disclosure groups"), ("tree", "Tree structure")], Preferences.FolderStructure, value => { Preferences.FolderStructure = value; SavePreferences(); }));
        folders.Children.Add(new FolderStructurePreview());
        var help = Section("Help");
        ToggleSwitch tips = new() { IsOn = Preferences.FeatureTipsEnabled };
        tips.Toggled += (_, _) => { Preferences.FeatureTipsEnabled = tips.IsOn; SavePreferences(); };
        StackPanel tipActions = new() { Orientation = Orientation.Horizontal, Spacing = 8 }; tipActions.Children.Add(tips);
        tipActions.Children.Add(Command("Reset tips", () => { Preferences.DismissedFeatureTips = []; SavePreferences(); }, "\uE777"));
        Row(help, "Feature tips", "Show contextual tips while working on a drawing.", tipActions);
        var updates = Section("Updates");
        Row(updates, "Automatically check for updates", "Automatic updates are not available in this Windows build.",
            DisabledToggle());
        Row(updates, "Check for updates", "", Command("Check for updates", null, "\uE72C"));
        var library = Section("My Files");
        StackPanel syncControls = new() { Orientation = Orientation.Horizontal, Spacing = 8 }; syncControls.Children.Add(DisabledToggle());
        syncControls.Children.Add(Command("Choose provider", () => CloudSyncRequested?.Invoke(this, EventArgs.Empty), "\uE753"));
        Row(library, "Cloud sync", "Coming soon. Your files are stored on this device.", syncControls);
    }
}
