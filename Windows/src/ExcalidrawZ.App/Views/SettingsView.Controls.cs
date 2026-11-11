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
        section.Children.Add(Text(title, "SettingsSectionHeaderStyle"));
        SettingsContent.Children.Add(section);
        return section;
    }

    private static void Row(StackPanel section, string title, string description, FrameworkElement? control = null)
    {
        Grid grid = new() { ColumnSpacing = 20, RowSpacing = 10 };
        grid.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
        StackPanel caption = Caption(title, description);
        grid.Children.Add(caption);
        if (control is not null)
        {
            Grid.SetColumn(control, 1);
            control.VerticalAlignment = VerticalAlignment.Center;
            AutomationProperties.SetName(control, title);
            grid.Children.Add(control);
            grid.SizeChanged += (_, args) =>
            {
                bool narrow = args.NewSize.Width < 600;
                Grid.SetColumnSpan(caption, narrow ? 2 : 1);
                Grid.SetRow(control, narrow ? 1 : 0);
                Grid.SetColumn(control, narrow ? 0 : 1);
                Grid.SetColumnSpan(control, narrow ? 2 : 1);
                control.HorizontalAlignment = narrow ? HorizontalAlignment.Left : HorizontalAlignment.Right;
                control.MaxWidth = Math.Max(1, args.NewSize.Width);
            };
        }
        section.Children.Add(new Border { Style = Resource<Style>("SettingsCardStyle"), Child = grid });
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

    private void BuildGeneral()
    {
        var appearance = Section("Appearance");
        (string, string)[] themes = [("system", "Automatic"), ("light", "Light"), ("dark", "Dark")];
        Row(appearance, "App appearance", "", Choice(themes, Preferences.AppTheme, value =>
        {
            Preferences.AppTheme = value;
            SavePreferences();
        }));
        Row(appearance, "Excalidraw appearance", "", Choice(themes, Preferences.CanvasTheme, value =>
        {
            Preferences.CanvasTheme = value;
            SavePreferences();
        }));

        var folders = Section("Folders");
        Row(folders, "Folder structure", "Windows currently uses the tree structure.",
            Choice([("disclosure", "Disclosure groups"), ("tree", "Tree structure")], "tree"));
        var shortcuts = Section("Keyboard shortcuts");
        Row(shortcuts, "Screen annotation", Preferences.AnnotationShortcutEnabled ? "A global shortcut can start or close screen annotation." : "Global shortcut is disabled.",
            Command("Record shortcut", () => { if (RecordAnnotationShortcut is { } record) _ = record(); }));
        Row(shortcuts, "Disable screen annotation shortcut", "The Tools menu remains available.",
            Command("Disable", () => { Preferences.AnnotationShortcutEnabled = false; SavePreferences(); }));
        var help = Section("Help");
        Row(help, "Feature tips", "Contextual feature tips are not available on Windows yet.",
            Command("Reset feature tips", null, "\uE777"));
        var updates = Section("Updates");
        Row(updates, "Automatically check for updates", "Automatic updates are not available in this Windows build.",
            DisabledToggle());
        Row(updates, "Check for updates", "", Command("Check for updates", null, "\uE72C"));
    }
}
