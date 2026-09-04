using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;

namespace ExcalidrawZ.App.Views;

public sealed partial class SettingsView : UserControl
{
    private string? activeCategory;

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

    public void ResetNavigation()
    {
        activeCategory = null;
        HideDetailPanels();
        SettingsHome.Visibility = Visibility.Visible;
    }

    public bool TryGoBack()
    {
        if (activeCategory is null)
        {
            return false;
        }

        activeCategory = null;
        HideDetailPanels();
        SettingsHome.Visibility = Visibility.Visible;
        AnimateIn(SettingsHome, forward: false);
        return true;
    }

    private void SettingsCategory_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string category })
        {
            return;
        }

        FrameworkElement target = GetCategoryPanel(category);
        activeCategory = category;
        SettingsHome.Visibility = Visibility.Collapsed;
        HideDetailPanels();
        target.Visibility = Visibility.Visible;
        AnimateIn(target, forward: true);
    }

    private FrameworkElement GetCategoryPanel(string category)
    {
        if (category == "general")
        {
            return GeneralSettingsPanel;
        }
        if (category == "excalidraw")
        {
            return ExcalidrawSettingsPanel;
        }
        if (category == "storage")
        {
            return StorageSettingsPanel;
        }
        if (category == "about")
        {
            return AboutSettingsPanel;
        }

        (SettingsCategoryTitle.Text, SettingsCategoryMessageTitle.Text, SettingsCategoryIcon.Glyph) = category switch
        {
            "media" => ("Media", "Media preferences", "\uEB9F"),
            "backups" => ("Backups", "Backup preferences", "\uE81C"),
            "security" => ("Security", "Security preferences", "\uEA18"),
            "ai" => ("AI", "AI preferences", "\uE945"),
            "fonts" => ("Fonts", "Font preferences", "\uE8D2"),
            _ => ("Settings", "Preferences", "\uE713"),
        };
        return SettingsCategoryPlaceholder;
    }

    private void HideDetailPanels()
    {
        GeneralSettingsPanel.Visibility = Visibility.Collapsed;
        ExcalidrawSettingsPanel.Visibility = Visibility.Collapsed;
        StorageSettingsPanel.Visibility = Visibility.Collapsed;
        AboutSettingsPanel.Visibility = Visibility.Collapsed;
        SettingsCategoryPlaceholder.Visibility = Visibility.Collapsed;
    }

    private static void AnimateIn(FrameworkElement element, bool forward)
    {
        var visual = ElementCompositionPreview.GetElementVisual(element);
        var compositor = visual.Compositor;
        var easing = compositor.CreateCubicBezierEasingFunction(
            new Vector2(0.1f, 0.9f),
            new Vector2(0.2f, 1f));

        var offset = compositor.CreateVector3KeyFrameAnimation();
        offset.InsertKeyFrame(
            0,
            new Vector3(forward ? 24 : -24, 0, 0));
        offset.InsertKeyFrame(1, Vector3.Zero, easing);
        offset.Duration = TimeSpan.FromMilliseconds(180);

        var opacity = compositor.CreateScalarKeyFrameAnimation();
        opacity.InsertKeyFrame(0, 0.25f);
        opacity.InsertKeyFrame(1, 1, easing);
        opacity.Duration = TimeSpan.FromMilliseconds(150);

        visual.StartAnimation("Offset", offset);
        visual.StartAnimation("Opacity", opacity);
    }
}

public sealed class ThemeChangedEventArgs(string theme) : EventArgs
{
    public string Theme { get; } = theme;
}
