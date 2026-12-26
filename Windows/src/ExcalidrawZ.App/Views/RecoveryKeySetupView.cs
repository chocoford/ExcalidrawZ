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
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(close, AppText.Get("Close"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(close, "RecoveryKeyClose");
        close.Click += (_, _) => CloseRequested?.Invoke(); Grid.SetColumn(close, 1); heading.Children.Add(close); Children.Add(heading);
        Children.Add(new TextBlock { Text = fileCount is null ? AppText.Get("SaveYourRecoveryKey_7f54608") : AppText.Get("ResetRecoveryKey_77c8063"), FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        if (fileCount is { } count) Children.Add(SettingsFormLayout.Text(AppText.Format("TemporarilyUnlockedDrawingS_3c3f8d2", count)));
        Children.Add(SettingsFormLayout.Text(fileCount is null
            ? AppText.Get("KeepThisKeySomewhereSafe_0c46ef0")
            : AppText.Get("ANewRecoveryKeyWill_4c91067")));
        Grid value = new() { ColumnSpacing = 10, ColumnDefinitions = { new() { Width = new(1, GridUnitType.Star) }, new() { Width = GridLength.Auto }, new() { Width = GridLength.Auto } } };
        value.Children.Add(new TextBox { Text = key, IsReadOnly = true, FontFamily = new("Consolas"), TextWrapping = TextWrapping.Wrap });
        copy = new() { Content = new FontIcon { Glyph = "\uE8C8", FontSize = 18 }, VerticalAlignment = VerticalAlignment.Center, Style = (Style)Application.Current.Resources["SubtleButtonStyle"] };
        ToolTipService.SetToolTip(copy, AppText.Get("CopyRecoveryKey_f735250")); Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(copy, AppText.Get("CopyRecoveryKey_f735250"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(copy, "RecoveryKeyCopy");
        copy.Click += (_, _) => CopyRequested?.Invoke(); Grid.SetColumn(copy, 1); value.Children.Add(copy);
        save = new() { Content = new FontIcon { Glyph = "\uE896", FontSize = 18 }, VerticalAlignment = VerticalAlignment.Center, Style = (Style)Application.Current.Resources["SubtleButtonStyle"] };
        ToolTipService.SetToolTip(save, AppText.Get("SaveRecoveryKey_65169c3")); Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(save, AppText.Get("SaveRecoveryKey_59e1972"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(save, "RecoveryKeySave");
        save.Click += (_, _) => SaveRequested?.Invoke(); Grid.SetColumn(save, 2); value.Children.Add(save); Children.Add(value);
        confirmed = new() { Content = fileCount is null ? AppText.Get("IHaveSavedMyRecovery_9f3d72e") : AppText.Get("IHaveSavedMyNew_bc6a6e6") };
        confirmed.Checked += (_, _) => ConfirmationChanged?.Invoke(); confirmed.Unchecked += (_, _) => ConfirmationChanged?.Invoke(); Children.Add(confirmed); Children.Add(error);
    }
    internal ContentDialog CreateDialog(XamlRoot root, ElementTheme theme)
    {
        ContentDialog dialog = new() { XamlRoot = root, RequestedTheme = theme, Content = this, PrimaryButtonText = resetting ? AppText.Get("ResetKey_5dec763") : AppText.Get("Continue_31fbef1"), CloseButtonText = AppText.Get("Cancel"), IsPrimaryButtonEnabled = false };
        DialogButtonRoles.Apply(dialog); return dialog;
    }
    public void SetWorking(bool value) { confirmed.IsEnabled = close.IsEnabled = copy.IsEnabled = save.IsEnabled = !value; }
    public void SetCopied() { copy.Content = new FontIcon { Glyph = "\uE73E", FontSize = 18 }; ToolTipService.SetToolTip(copy, AppText.Get("Copied_8d525e5")); }
    public void SetSaved() { save.Content = new FontIcon { Glyph = "\uE73E", FontSize = 18 }; ToolTipService.SetToolTip(save, AppText.Get("Saved_b5c120b")); }
    public void SetError(string? message) { error.Message = message ?? ""; error.IsOpen = !string.IsNullOrEmpty(message); }
}
