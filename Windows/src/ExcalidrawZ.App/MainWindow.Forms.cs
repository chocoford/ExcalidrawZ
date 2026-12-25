using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private async Task<bool> ShowCloudFormAsync(string title, UIElement content, string action, XamlRoot? root = null, CancellationToken token = default)
    {
        ContentDialog dialog = new() { XamlRoot = root ?? RootGrid.XamlRoot, RequestedTheme = RootGrid.ActualTheme };
        StackPanel body = new() { Spacing = 16 };
        Grid header = new() { ColumnDefinitions = { new() { Width = new GridLength(1, GridUnitType.Star) }, new() { Width = GridLength.Auto } } };
        header.Children.Add(new TextBlock { Text = title, FontSize = 20, VerticalAlignment = VerticalAlignment.Center });
        Button close = new() { Content = new FontIcon { Glyph = "\uE711", FontSize = 12 }, Style = (Style)Application.Current.Resources["SubtleButtonStyle"] };
        AutomationProperties.SetName(close, AppText.Get("Close"));
        close.Click += (_, _) => dialog.Hide(); Grid.SetColumn(close, 1); header.Children.Add(close); body.Children.Add(header); body.Children.Add(content);
        StackPanel footer = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        bool confirmed = false; Button cancel = new() { Content = AppText.Get("Cancel") }; cancel.Click += (_, _) => dialog.Hide();
        Button primary = new() { Content = action, Style = (Style)Application.Current.Resources[action == "Delete" ? "DangerButtonStyle" : "AccentButtonStyle"] };
        primary.Click += (_, _) => { confirmed = true; dialog.Hide(); }; footer.Children.Add(cancel); footer.Children.Add(primary); body.Children.Add(footer); dialog.Content = body;
        await ShowCancellableDialogAsync(dialog, token);
        return confirmed;
    }

    private static async Task<ContentDialogResult> ShowCancellableDialogAsync(ContentDialog dialog, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var dispatcher = dialog.DispatcherQueue;
        bool showing = true;
        using var registration = token.Register(() => dispatcher.TryEnqueue(() =>
        {
            if (showing) dialog.Hide();
        }));
        try
        {
            ContentDialogResult result = await dialog.ShowAsync();
            token.ThrowIfCancellationRequested();
            return result;
        }
        finally { showing = false; }
    }
}
