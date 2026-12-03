using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace ExcalidrawZ.App.Views;

public sealed class RecoveryKeySetupView : StackPanel
{
    private readonly CheckBox confirmed;
    private readonly InfoBar error = new() { IsOpen = false, IsClosable = false, Severity = InfoBarSeverity.Error };
    private readonly Button close, copy, save;
    private readonly bool resetting;
    public event Action? CloseRequested;
    public event Action? CopyRequested;
    public event Action? SaveRequested;
    public event Action? ConfirmationChanged;
    public bool IsConfirmed => confirmed.IsChecked == true;

    public RecoveryKeySetupView(string key, int? fileCount)
    {
        Spacing = 18; MinWidth = 280; MaxWidth = 480;
        resetting = fileCount is not null;
        Grid heading = new() { ColumnDefinitions = { new() { Width = new(1, GridUnitType.Star) }, new() { Width = GridLength.Auto } } };
        heading.Children.Add(new FontIcon { Glyph = "\uE8D7", FontSize = 42, HorizontalAlignment = HorizontalAlignment.Left, Foreground = (Brush)Application.Current.Resources["SystemControlHighlightAccentBrush"] });
        close = new() { Content = new FontIcon { Glyph = "\uE711", FontSize = 12 }, Style = (Style)Application.Current.Resources["SubtleButtonStyle"], VerticalAlignment = VerticalAlignment.Top };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(close, "Close");
        close.Click += (_, _) => CloseRequested?.Invoke(); Grid.SetColumn(close, 1); heading.Children.Add(close); Children.Add(heading);
        Children.Add(new TextBlock { Text = fileCount is null ? "Save your recovery key" : "Reset Recovery Key", FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        if (fileCount is { } count) Children.Add(SettingsFormLayout.Text($"{count} temporarily unlocked drawing(s)"));
        Children.Add(SettingsFormLayout.Text(fileCount is null
            ? "Keep this key somewhere safe. You will need it to recover locked drawings on another device."
            : "A new Recovery Key will replace the key for unlocked drawings, their protected history and encrypted backups. Save the new key before continuing."));
        Grid value = new() { ColumnSpacing = 10, ColumnDefinitions = { new() { Width = new(1, GridUnitType.Star) }, new() { Width = GridLength.Auto }, new() { Width = GridLength.Auto } } };
        value.Children.Add(new TextBox { Text = key, IsReadOnly = true, FontFamily = new("Consolas"), TextWrapping = TextWrapping.Wrap });
        copy = new() { Content = new FontIcon { Glyph = "\uE8C8", FontSize = 18 }, VerticalAlignment = VerticalAlignment.Center, Style = (Style)Application.Current.Resources["SubtleButtonStyle"] };
        ToolTipService.SetToolTip(copy, "Copy Recovery Key"); Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(copy, "Copy Recovery Key");
        copy.Click += (_, _) => CopyRequested?.Invoke(); Grid.SetColumn(copy, 1); value.Children.Add(copy);
        save = new() { Content = new FontIcon { Glyph = "\uE896", FontSize = 18 }, VerticalAlignment = VerticalAlignment.Center, Style = (Style)Application.Current.Resources["SubtleButtonStyle"] };
        ToolTipService.SetToolTip(save, "Save Recovery Key…"); Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(save, "Save Recovery Key");
        save.Click += (_, _) => SaveRequested?.Invoke(); Grid.SetColumn(save, 2); value.Children.Add(save); Children.Add(value);
        confirmed = new() { Content = fileCount is null ? "I have saved my recovery key" : "I have saved my new recovery key" };
        confirmed.Checked += (_, _) => ConfirmationChanged?.Invoke(); confirmed.Unchecked += (_, _) => ConfirmationChanged?.Invoke(); Children.Add(confirmed); Children.Add(error);
    }
    internal ContentDialog CreateDialog(XamlRoot root, ElementTheme theme)
    {
        ContentDialog dialog = new() { XamlRoot = root, RequestedTheme = theme, Content = this, PrimaryButtonText = resetting ? "Reset Key" : "Continue", CloseButtonText = "Cancel", IsPrimaryButtonEnabled = false };
        DialogButtonRoles.Apply(dialog); return dialog;
    }
    public void SetWorking(bool value) { confirmed.IsEnabled = close.IsEnabled = copy.IsEnabled = save.IsEnabled = !value; }
    public void SetCopied() { copy.Content = new FontIcon { Glyph = "\uE73E", FontSize = 18 }; ToolTipService.SetToolTip(copy, "Copied"); }
    public void SetSaved() { save.Content = new FontIcon { Glyph = "\uE73E", FontSize = 18 }; ToolTipService.SetToolTip(save, "Saved"); }
    public void SetError(string? message) { error.Message = message ?? ""; error.IsOpen = !string.IsNullOrEmpty(message); }
}
