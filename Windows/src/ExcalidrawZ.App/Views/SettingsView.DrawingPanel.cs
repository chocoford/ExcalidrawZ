using System.Text.Json.Nodes;
using ExcalidrawZ.Domain.Preferences;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ExcalidrawZ.App.Views;

public sealed partial class SettingsView
{
    private void BuildDrawingPanel()
    {
        StackPanel section = Section("Default drawing settings");
        DrawingSettingsPanel panel = new()
        {
            Width = 260,
            MaxWidth = 260,
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(12),
        };
        panel.SetSettings(Preferences.DrawingDefaults);
        panel.SettingsChanged += (_, args) =>
        {
            Preferences.DrawingDefaults = AppPreferences.SelectDrawingSettings(args.Settings);
            SavePreferences();
        };

        StackPanel actions = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
        actions.Children.Add(Command("Capture current settings", CaptureDrawingSettings is null ? null : () =>
        {
            if (CaptureDrawingSettings.Invoke() is not JsonObject captured)
            {
                return;
            }
            Preferences.DrawingDefaults = AppPreferences.SelectDrawingSettings(captured);
            SavePreferences();
            panel.SetSettings(Preferences.DrawingDefaults);
        }, "\uE896"));
        actions.Children.Add(Command("Reset", () =>
        {
            Preferences.DrawingDefaults = new();
            SavePreferences();
            panel.SetSettings(Preferences.DrawingDefaults);
        }, "\uE777"));
        actions.SizeChanged += (_, args) => actions.Orientation =
            args.NewSize.Width < 440 ? Orientation.Vertical : Orientation.Horizontal;
        StackPanel drawing = new() { Spacing = 12, Margin = new(12) }; drawing.Children.Add(actions); drawing.Children.Add(panel);
        section.Children.Add(new SettingsFormGroup(drawing));
        section.Children.Add(Text("These defaults apply to new canvases."));
    }
}
