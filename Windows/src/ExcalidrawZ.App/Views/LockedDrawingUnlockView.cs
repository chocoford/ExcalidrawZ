using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace ExcalidrawZ.App.Views;

internal sealed class LockedDrawingUnlockView : StackPanel
{
    internal TextBlock Message { get; } = new() { Text = "Unlock with Windows Hello to continue.", TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
    internal Button SystemUnlock { get; } = new() { Content = "Unlock", HorizontalAlignment = HorizontalAlignment.Center, Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
    internal HyperlinkButton Recovery { get; } = new() { Content = "Use Recovery Key", HorizontalAlignment = HorizontalAlignment.Center };

    internal LockedDrawingUnlockView(string title = "This drawing is locked")
    {
        Spacing = 16; HorizontalAlignment = HorizontalAlignment.Center; VerticalAlignment = VerticalAlignment.Center; MaxWidth = 380; Margin = new(24);
        Children.Add(new FontIcon { Glyph = "\uE72E", FontSize = 36 });
        Children.Add(new TextBlock { Text = title, FontSize = 22, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextAlignment = TextAlignment.Center });
        Children.Add(Message); Children.Add(SystemUnlock); Children.Add(Recovery);
        ToolTipService.SetToolTip(SystemUnlock, "Unlock with Windows Hello"); AutomationProperties.SetName(SystemUnlock, "Unlock with Windows Hello");
    }
}
