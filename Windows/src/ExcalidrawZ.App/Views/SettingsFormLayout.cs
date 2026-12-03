using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace ExcalidrawZ.App.Views;

// The grouped Form has one surface per section, with unboxed rows inside.
internal static class SettingsFormLayout
{
    internal static TextBlock Text(string value, string style = "SettingsCardDescriptionStyle") => new()
    {
        Text = value, Style = (Style)Application.Current.Resources[style], TextWrapping = TextWrapping.Wrap,
    };

    internal static StackPanel Section(string title, string? description = null)
    {
        StackPanel section = new() { Spacing = 4 };
        section.Children.Add(Text(title, "SettingsSectionHeaderStyle"));
        if (!string.IsNullOrEmpty(description)) section.Children.Add(Text(description));
        return section;
    }

    internal static Border Row(string title, string description = "", FrameworkElement? control = null, string? glyph = null, FrameworkElement? labelAccessory = null, FrameworkElement? detailAccessory = null)
    {
        Grid grid = new() { ColumnSpacing = 16 };
        grid.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
        Grid caption = new() { ColumnSpacing = glyph is null ? 0 : 12 };
        caption.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        caption.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        if (glyph is not null) caption.Children.Add(new FontIcon { Glyph = glyph, Style = (Style)Application.Current.Resources["SettingsSecondaryIconStyle"], VerticalAlignment = VerticalAlignment.Top, Margin = new(0, 3, 0, 0) });
        StackPanel labels = new() { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        TextBlock label = Text(title, glyph is null ? "SettingsFormLabelStyle" : "SettingsCardTitleStyle");
        if (labelAccessory is null) labels.Children.Add(label);
        else
        {
            StackPanel heading = new() { Orientation = Orientation.Horizontal, Spacing = 4 };
            heading.Children.Add(label); heading.Children.Add(labelAccessory); labels.Children.Add(heading);
        }
        if (description.Length > 0) labels.Children.Add(Text(description));
        if (detailAccessory is not null) labels.Children.Add(detailAccessory);
        Grid.SetColumn(labels, 1); caption.Children.Add(labels); grid.Children.Add(caption);
        if (control is not null)
        {
            AutomationProperties.SetName(control, title);
            Grid.SetColumn(control, 1); control.VerticalAlignment = VerticalAlignment.Center; grid.Children.Add(control);
            grid.SizeChanged += (_, args) =>
            {
                bool narrow = args.NewSize.Width < 560;
                grid.RowSpacing = narrow ? 10 : 0;
                Grid.SetColumnSpan(caption, narrow ? 2 : 1);
                Grid.SetRow(control, narrow ? 1 : 0); Grid.SetColumn(control, narrow ? 0 : 1);
                Grid.SetColumnSpan(control, narrow ? 2 : 1);
                control.HorizontalAlignment = narrow ? HorizontalAlignment.Left : HorizontalAlignment.Right;
                control.MaxWidth = Math.Max(1, args.NewSize.Width);
            };
        }
        else Grid.SetColumnSpan(caption, 2);
        return new Border { Style = (Style)Application.Current.Resources["SettingsFormRowStyle"], Child = grid };
    }

    internal static Grid Header(string title, string description, string? glyph, FrameworkElement? accessory = null, bool compact = false)
    {
        Grid header = new() { ColumnSpacing = 22, RowSpacing = 12 };
        header.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        header.RowDefinitions.Add(new() { Height = GridLength.Auto });
        header.RowDefinitions.Add(new() { Height = GridLength.Auto });
        Grid caption = new() { ColumnSpacing = 16 };
        caption.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        caption.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        if (glyph is not null)
        {
            FontIcon icon = new() { Glyph = glyph, FontSize = 18, Margin = new(0, 2, 0, 0), VerticalAlignment = VerticalAlignment.Top };
            icon.Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemControlHighlightAccentBrush"]; caption.Children.Add(icon);
        }
        else caption.ColumnSpacing = 0;
        StackPanel titles = new() { Spacing = 6 };
        titles.Children.Add(new TextBlock { Text = title, FontSize = compact ? 14 : 18, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        if (description.Length > 0) titles.Children.Add(Text(description));
        Grid.SetColumn(titles, 1); caption.Children.Add(titles); header.Children.Add(caption);
        if (accessory is not null)
        {
            Grid.SetColumn(accessory, 1); header.Children.Add(accessory);
            header.SizeChanged += (_, args) =>
            {
                bool narrow = args.NewSize.Width < (compact ? 360 : 600);
                header.RowSpacing = narrow ? 12 : 0;
                Grid.SetColumnSpan(caption, narrow ? 2 : 1);
                Grid.SetRow(accessory, narrow ? 1 : 0); Grid.SetColumn(accessory, narrow ? 0 : 1);
                Grid.SetColumnSpan(accessory, narrow ? 2 : 1);
                accessory.HorizontalAlignment = narrow ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            };
        }
        else Grid.SetColumnSpan(caption, 2);
        return header;
    }
}
