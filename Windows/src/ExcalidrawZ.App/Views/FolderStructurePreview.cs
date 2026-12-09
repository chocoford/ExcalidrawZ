using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ExcalidrawZ.App.Views;

internal sealed class FolderStructurePreview : Grid
{
    internal FolderStructurePreview()
    {
        ColumnSpacing = 20; Margin = new(12); ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) }); ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        for (int index = 0; index < 2; index++)
        {
            StackPanel sample = new() { Spacing = 6, MaxWidth = 200, HorizontalAlignment = HorizontalAlignment.Left };
            sample.Children.Add(SettingsFormLayout.Text(index == 0 ? AppText.Get("DisclosureGroups_3ee330d") : AppText.Get("TreeStructure_4a7fa41"), "SettingsSectionHeaderStyle"));
            sample.Children.Add(Line("Folder", "\uE8B7", 0)); sample.Children.Add(Line("Subfolder", "\uE8B7", 16));
            if (index == 0) sample.Children.Add(Line("Drawing", "\uE8A5", 32));
            else sample.Children.Add(Line("Subfolder", "\uE8B7", 32));
            Grid.SetColumn(sample, index); Children.Add(sample);
        }
    }
    private static StackPanel Line(string title, string glyph, double indent)
    {
        StackPanel row = new() { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new(indent, 0, 0, 0) };
        row.Children.Add(new FontIcon { Glyph = glyph, FontSize = 12 }); row.Children.Add(SettingsFormLayout.Text(title)); return row;
    }
}
