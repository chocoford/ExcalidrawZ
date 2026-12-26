using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace ExcalidrawZ.App.Views;

internal sealed class LockedDrawingUnlockView : StackPanel
{
    internal TextBlock Message { get; } = new() { Text = AppText.Get("UnlockWithWindowsHelloTo_dbe7716"), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
    internal Button SystemUnlock { get; } = new() { Content = AppText.Get("Unlock_4ac709a"), HorizontalAlignment = HorizontalAlignment.Center, Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
    internal HyperlinkButton Recovery { get; } = new() { Content = AppText.Get("UseRecoveryKey_b10a76e"), HorizontalAlignment = HorizontalAlignment.Center };

    internal LockedDrawingUnlockView(string title = "This drawing is locked")
    {
        Spacing = 16; HorizontalAlignment = HorizontalAlignment.Center; VerticalAlignment = VerticalAlignment.Center; MaxWidth = 380; Margin = new(24);
        Children.Add(new FontIcon { Glyph = "\uE72E", FontSize = 36 });
        Children.Add(new TextBlock { Text = title, FontSize = 22, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextAlignment = TextAlignment.Center });
        Children.Add(Message); Children.Add(SystemUnlock); Children.Add(Recovery);
        ToolTipService.SetToolTip(SystemUnlock, AppText.Get("UnlockWithWindowsHello_c7ae2ff")); AutomationProperties.SetName(SystemUnlock, AppText.Get("UnlockWithWindowsHello_c7ae2ff"));
    }
}
