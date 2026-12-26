using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace ExcalidrawZ.App.Views;

internal static class BackupViewFormatting
{
    internal static FontIcon Icon(Symbol symbol, double size) => new() { Glyph = char.ConvertFromUtf32((int)symbol), FontSize = size };
    internal static string Files(int count) => AppText.Format("BackupFileCount", count);
    internal static string Size(long bytes) => bytes switch
    {
        < 1024 => $"{bytes:N0} B", < 1024 * 1024 => $"{bytes / 1024d:0.#} KB",
        < 1024L * 1024 * 1024 => $"{bytes / (1024d * 1024):0.#} MB", _ => $"{bytes / (1024d * 1024 * 1024):0.#} GB",
    };
    internal static string Date(DateTimeOffset date) => date.ToLocalTime().ToString("D", CultureInfo.CurrentCulture);
    internal static string Time(DateTimeOffset date) => date.ToLocalTime().ToString("t", CultureInfo.CurrentCulture);
    internal static string Day(DateTimeOffset date) => date.LocalDateTime.Date == DateTime.Today ? AppText.Get("Today_2b065c7") : date.LocalDateTime.Date == DateTime.Today.AddDays(-1) ? AppText.Get("Yesterday_5661812") : date.ToLocalTime().ToString("d", CultureInfo.CurrentCulture);
    internal static TextBlock Title(string text, double size = 20) => new() { Text = text, FontSize = size, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    internal static StackPanel Label(string title, string subtitle)
    {
        StackPanel label = new() { Spacing = 4 }; label.Children.Add(Title(title, 14)); label.Children.Add(SettingsFormLayout.Text(subtitle)); return label;
    }
    internal static StackPanel IconLabel(Symbol icon, string text)
    {
        StackPanel label = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
        label.Children.Add(BackupViewFormatting.Icon(icon, 14)); label.Children.Add(new TextBlock { Text = text, FontSize = 14 }); return label;
    }
    internal static Border Hero()
    {
        FontIcon icon = Icon(Symbol.SaveLocal, 32);
        icon.Foreground = (Brush)Application.Current.Resources["SystemControlHighlightAccentBrush"];
        return new Border { Width = 76, Height = 76, CornerRadius = new(38), BorderThickness = new(1),
            BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"], Background = (Brush)Application.Current.Resources["ControlFillColorSecondaryBrush"],
            Child = icon, HorizontalAlignment = HorizontalAlignment.Center };
    }
}
