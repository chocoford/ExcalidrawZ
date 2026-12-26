using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ExcalidrawZ.App.Views;

public sealed class SettingsFormGroup : UserControl
{
    private readonly StackPanel rows = new();
    public SettingsFormGroup(params FrameworkElement[] content)
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        Content = new Border { Style = (Style)Application.Current.Resources["SettingsFormGroupStyle"], Child = rows };
        foreach (var row in content) Add(row);
    }
    public void Add(FrameworkElement row)
    {
        if (rows.Children.Count > 0) rows.Children.Add(new Border { Style = (Style)Application.Current.Resources["SettingsFormSeparatorStyle"] });
        rows.Children.Add(row);
    }
    public void Clear() => rows.Children.Clear();
}
