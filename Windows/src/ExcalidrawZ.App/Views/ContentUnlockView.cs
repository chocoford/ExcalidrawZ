using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace ExcalidrawZ.App.Views;

public sealed class ContentUnlockView : StackPanel
{
    private readonly StackPanel systemPanel = new() { Spacing = 12 };
    private readonly StackPanel recoveryPanel = new() { Spacing = 10 };
    private readonly PasswordBox recovery = new() { PlaceholderText = AppText.Get("EDZ_ad82c22"), PasswordRevealMode = PasswordRevealMode.Peek };
    private readonly InfoBar error = new() { IsOpen = false, Severity = InfoBarSeverity.Error, IsClosable = false };
    private readonly TextBlock fallback = SettingsFormLayout.Text("");
    private readonly Button close;
    private readonly HyperlinkButton useRecovery, useSystem, delete;
    private readonly ProgressRing progress = new() { Width = 20, Height = 20, IsActive = false, Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Left };
    private bool systemAvailable, recoveryMode, busy;
    public event Action? CloseRequested;
    public event Action? StateChanged;
    public event Action? DeleteRequested;
    public bool UsesRecoveryKey => recoveryMode;
    public string RecoveryKey => recovery.Password;
    public bool CanUnlock => !busy && (recoveryMode ? !string.IsNullOrWhiteSpace(recovery.Password) : systemAvailable);

    public ContentUnlockView(string title, string description, bool systemAvailable, bool recoveryOnly, string? fallbackReason = null)
    {
        Spacing = 14; MinWidth = 280; MaxWidth = 440; this.systemAvailable = systemAvailable;
        Grid header = new() { ColumnSpacing = 12, ColumnDefinitions = { new() { Width = GridLength.Auto }, new() { Width = new(1, GridUnitType.Star) }, new() { Width = GridLength.Auto } } };
        header.Children.Add(new FontIcon { Glyph = "\uE72E", FontSize = 32, Foreground = (Brush)Application.Current.Resources["SystemControlHighlightAccentBrush"] });
        TextBlock caption = new() { Text = title, FontSize = 20, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(caption, 1); header.Children.Add(caption);
        close = new() { Content = new FontIcon { Glyph = "\uE711", FontSize = 12 }, Style = (Style)Application.Current.Resources["SubtleButtonStyle"] };
        AutomationProperties.SetName(close, AppText.Get("Close")); close.Click += (_, _) => CloseRequested?.Invoke(); Grid.SetColumn(close, 2); header.Children.Add(close);
        Children.Add(header); Children.Add(SettingsFormLayout.Text(description));
        systemPanel.Children.Add(SettingsFormLayout.Text(AppText.Get("UseWindowsHelloToUnlock_f552099")));
        useRecovery = new() { Content = AppText.Get("UseRecoveryKey_b10a76e"), Padding = new(0), HorizontalAlignment = HorizontalAlignment.Left };
        useRecovery.Click += (_, _) => ShowRecoveryKey(focus: true); systemPanel.Children.Add(useRecovery); Children.Add(systemPanel);
        recoveryPanel.Children.Add(fallback);
        recovery.PasswordChanged += (_, _) => StateChanged?.Invoke(); recoveryPanel.Children.Add(recovery);
        useSystem = new() { Content = AppText.Get("BackToWindowsHello_6233294"), Padding = new(0), HorizontalAlignment = HorizontalAlignment.Left };
        useSystem.Click += (_, _) => ShowSystem(); recoveryPanel.Children.Add(useSystem); Children.Add(recoveryPanel);
        Children.Add(progress); Children.Add(error);
        delete = new() { Content = AppText.Get("DeleteThisFile_8314cd6"), Padding = new(0), Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Left, Foreground = (Brush)Application.Current.Resources["SystemFillColorCriticalBrush"] };
        delete.Click += (_, _) => DeleteRequested?.Invoke(); Children.Add(delete);
        fallback.Text = fallbackReason ?? "Enter the Recovery Key for this content.";
        recoveryMode = recoveryOnly || !systemAvailable; RenderMode();
    }

    internal ContentDialog CreateDialog(XamlRoot root, ElementTheme theme)
    {
        ContentDialog dialog = new() { XamlRoot = root, RequestedTheme = theme, Content = this, PrimaryButtonText = AppText.Get("Unlock_4ac709a"), CloseButtonText = AppText.Get("Cancel") };
        DialogButtonRoles.Apply(dialog);
        dialog.IsPrimaryButtonEnabled = CanUnlock;
        StateChanged += () => dialog.IsPrimaryButtonEnabled = CanUnlock;
        return dialog;
    }
    public void ShowRecoveryKey(bool focus = false)
    {
        recoveryMode = true; RenderMode();
        if (focus && IsLoaded) recovery.Focus(FocusState.Programmatic);
    }
    public void ShowSystem() { recoveryMode = false; RenderMode(); }
    public void SetSystemUnavailable(string reason) { systemAvailable = false; fallback.Text = reason; ShowRecoveryKey(); }
    public void SetWorking(bool value)
    {
        busy = value; close.IsEnabled = recovery.IsEnabled = useRecovery.IsEnabled = useSystem.IsEnabled = delete.IsEnabled = !value;
        progress.IsActive = value; progress.Visibility = value ? Visibility.Visible : Visibility.Collapsed; StateChanged?.Invoke();
    }
    public void SetError(string? message, bool allowDelete = false)
    {
        error.Message = message ?? ""; error.IsOpen = !string.IsNullOrEmpty(message); delete.Visibility = allowDelete ? Visibility.Visible : Visibility.Collapsed;
    }
    public void ClearKey() => recovery.Password = "";
    private void RenderMode()
    {
        systemPanel.Visibility = recoveryMode ? Visibility.Collapsed : Visibility.Visible;
        recoveryPanel.Visibility = recoveryMode ? Visibility.Visible : Visibility.Collapsed;
        useSystem.Visibility = systemAvailable ? Visibility.Visible : Visibility.Collapsed;
        StateChanged?.Invoke();
    }
}
