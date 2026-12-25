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

    private static void Row(StackPanel section, string title, string description, FrameworkElement? control = null,
        FrameworkElement? detailAccessory = null)
    {
        var group = section.Children.OfType<SettingsFormGroup>().FirstOrDefault();
        if (group is null)
        {
            group = new(); section.Children.Add(group);
        }
        group.Add(SettingsFormLayout.Row(title, description, control, detailAccessory: detailAccessory));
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
        RadioButtons choice = new() { ItemsSource = new[] { AppText.Get("Light"), AppText.Get("Dark"), AppText.Get("Automatic_d461a49") }, MaxColumns = 3, SelectedIndex = Array.IndexOf(ids, selected) };
        choice.SelectionChanged += (_, _) => { if (choice.SelectedIndex >= 0) changed(ids[choice.SelectedIndex]); };
        return choice;
    }

    private void BuildGeneral()
    {
        var appearance = Section(AppText.Get("Appearance"));
        Row(appearance, AppText.Get("AppAppearance_46821f0"), "", AppearanceChoice(Preferences.AppTheme, value =>
        {
            Preferences.AppTheme = value;
            SavePreferences();
        }));
        Row(appearance, AppText.Get("ExcalidrawAppearance_7970450"), "", AppearanceChoice(Preferences.CanvasTheme, value =>
        {
            Preferences.CanvasTheme = value;
            SavePreferences();
        }));

        var shortcuts = Section(AppText.Get("KeyboardShortcuts_e9bef0b"));
        string ShortcutLabel()
        {
            if (!Preferences.AnnotationShortcutEnabled) return AppText.Get("RecordShortcut_8cb3da9");
            List<string> parts = []; uint flags = Preferences.AnnotationShortcutModifiers;
            if ((flags & 2) != 0) parts.Add("Ctrl"); if ((flags & 1) != 0) parts.Add("Alt"); if ((flags & 4) != 0) parts.Add("Shift"); if ((flags & 8) != 0) parts.Add("Win");
            parts.Add(((Windows.System.VirtualKey)Preferences.AnnotationShortcutKey).ToString()); return string.Join(" + ", parts);
        }
        StackPanel shortcut = new() { Orientation = Orientation.Horizontal, Spacing = 4 };
        Button recordShortcut = new() { Content = ShortcutLabel() };
        recordShortcut.Click += async (_, _) => { if (RecordAnnotationShortcut is { } record) { await record(); recordShortcut.Content = ShortcutLabel(); } };
        shortcut.Children.Add(recordShortcut); shortcut.Children.Add(IconCommand(AppText.Get("DisableScreenAnnotationShortcut_748d100"), "\uE711", () => { Preferences.AnnotationShortcutEnabled = false; SavePreferences(); recordShortcut.Content = ShortcutLabel(); }));
        Row(shortcuts, AppText.Get("ScreenAnnotation_9582e24"), "", shortcut);
        var folders = Section("");
        Row(folders, AppText.Get("FolderStructure_4dee0b3"), "", Choice([("disclosure", AppText.Get("DisclosureGroups_3ee330d")), ("tree", AppText.Get("TreeStructure_4a7fa41"))], Preferences.FolderStructure, value => { Preferences.FolderStructure = value; SavePreferences(); }));
        folders.Children.Add(new FolderStructurePreview());
        var help = Section(AppText.Get("MenuHelp"));
        ToggleSwitch tips = new() { IsOn = Preferences.FeatureTipsEnabled };
        tips.Toggled += (_, _) => { Preferences.FeatureTipsEnabled = tips.IsOn; SavePreferences(); };
        StackPanel tipActions = new() { Orientation = Orientation.Horizontal, Spacing = 8 }; tipActions.Children.Add(tips);
        tipActions.Children.Add(Command(AppText.Get("ResetTips_00c83b5"), () => { Preferences.DismissedFeatureTips = []; SavePreferences(); }, "\uE777"));
        Row(help, AppText.Get("FeatureTips_fad197a"), AppText.Get("ShowContextualTipsWhileWorking_537c821"), tipActions);
        BuildUpdateSettings();
        var library = Section(AppText.Get("MyFiles_a1acced"));
        ToggleSwitch showMyFiles = new() { IsOn = Preferences.ShowMyFiles };
        showMyFiles.Toggled += (_, _) => { Preferences.ShowMyFiles = showMyFiles.IsOn; SavePreferences(); };
        Row(library, AppText.Get("settingsGeneralShowMyFiles"), AppText.Get("settingsGeneralShowMyFilesHint"), showMyFiles);
        StackPanel syncControls = new() { Orientation = Orientation.Horizontal, Spacing = 8 }; syncControls.Children.Add(DisabledToggle());
        syncControls.Children.Add(Command(AppText.Get("ChooseProvider_c95521b"), () => CloudSyncRequested?.Invoke(this, EventArgs.Empty), "\uE753"));
        Row(library, AppText.Get("CloudSync_b656469"), AppText.Get("ComingSoonYourFilesAre_b8a1a74"), syncControls);
    }
}
