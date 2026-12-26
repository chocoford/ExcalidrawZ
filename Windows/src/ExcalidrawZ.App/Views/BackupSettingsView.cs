using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace ExcalidrawZ.App.Views;

public sealed class BackupSettingsView : UserControl
{
    public BackupBrowserView Browser { get; } = new();

    public BackupSettingsView()
    {
        Content = new Border
        {
            CornerRadius = new(12), BorderThickness = new(1),
            BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
            Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
            Child = Browser,
        };
    }

    public void SetBusy(bool value) => Browser.SetBusy(value);
}
