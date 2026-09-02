using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ExcalidrawZ.App.Views;

public sealed partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();
    }

    public event EventHandler<ThemeChangedEventArgs>? ThemeChanged;

    private void ThemeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ComboBox { SelectedItem: ComboBoxItem { Tag: string theme } })
        {
            ThemeChanged?.Invoke(this, new ThemeChangedEventArgs(theme));
        }
    }
}

public sealed class ThemeChangedEventArgs(string theme) : EventArgs
{
    public string Theme { get; } = theme;
}
