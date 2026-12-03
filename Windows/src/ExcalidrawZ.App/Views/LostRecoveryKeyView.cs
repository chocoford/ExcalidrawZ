using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace ExcalidrawZ.App.Views;

public sealed class LostRecoveryKeyView : StackPanel
{
    private readonly TextBox confirmation = new() { PlaceholderText = "DELETE" };
    private readonly InfoBar error = new() { Severity = InfoBarSeverity.Error, IsOpen = false, IsClosable = false };
    private readonly TextBlock count = SettingsFormLayout.Text("");
    private readonly Button close;
    private int affectedCount, backupCount;
    private bool working;
    public event Action? ConfirmationChanged;
    public event Action? CloseRequested;
    public bool IsConfirmed => !working && affectedCount + backupCount > 0 && confirmation.Text.Trim() == "DELETE";

    public LostRecoveryKeyView(int affectedCount)
    {
        Spacing = 18; MinWidth = 280; MaxWidth = 480;
        Grid header = new() { ColumnDefinitions = { new() { Width = new(1, GridUnitType.Star) }, new() { Width = GridLength.Auto } } };
        header.Children.Add(new FontIcon { Glyph = "\uE7BA", FontSize = 42, HorizontalAlignment = HorizontalAlignment.Left, Foreground = (Brush)Application.Current.Resources["SystemFillColorCriticalBrush"] });
        close = new() { Content = new FontIcon { Glyph = "\uE711", FontSize = 12 }, Style = (Style)Application.Current.Resources["SubtleButtonStyle"], VerticalAlignment = VerticalAlignment.Top };
        close.Click += (_, _) => { if (!working) CloseRequested?.Invoke(); }; Grid.SetColumn(close, 1); header.Children.Add(close); Children.Add(header);
        Children.Add(new TextBlock { Text = "Lost Recovery Key?", FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        Children.Add(SettingsFormLayout.Text("Without your Recovery Key or system unlock, locked content cannot be recovered. You can permanently delete it to start using a new key."));
        StackPanel affected = new() { Spacing = 10 };
        var warning = SettingsFormLayout.Text("This permanently deletes:", "SettingsCardTitleStyle"); warning.Foreground = (Brush)Application.Current.Resources["SystemFillColorCriticalBrush"]; affected.Children.Add(warning);
        affected.Children.Add(count);
        affected.Children.Add(SettingsFormLayout.Text("Encrypted drawing copies in local backups will also be deleted. Drawings without a lock, folders and unencrypted backup files are kept."));
        Children.Add(new Border { Padding = new(14), CornerRadius = new(8), Background = (Brush)Application.Current.Resources["SystemFillColorCriticalBackgroundBrush"], Child = affected });
        Children.Add(SettingsFormLayout.Text("Type DELETE to confirm.", "SettingsCardTitleStyle"));
        confirmation.TextChanged += (_, _) => ConfirmationChanged?.Invoke(); Children.Add(confirmation); Children.Add(error);
        SetCount(affectedCount);
    }
    public void SetCount(int value, int encryptedBackups = 0)
    {
        affectedCount = value; backupCount = encryptedBackups;
        count.Text = $"Locked files (including Recently Deleted): {value}\nEncrypted backup drawings: {encryptedBackups}";
        confirmation.Text = ""; ConfirmationChanged?.Invoke();
    }
    public void SetWorking(bool value) { working = value; confirmation.IsEnabled = close.IsEnabled = !value; ConfirmationChanged?.Invoke(); }
    public void SetError(string? message) { error.Message = message ?? ""; error.IsOpen = !string.IsNullOrEmpty(message); }
}
