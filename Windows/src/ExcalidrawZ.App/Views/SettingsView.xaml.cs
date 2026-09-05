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
        ResetNavigation();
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
        SettingsBreadcrumb.ItemsSource = new[] { "Settings" };
    }

    public bool TryGoBack()
    {
        if (activeCategory is null)
        {
            return false;
        }

        ResetNavigation();
        AnimateIn(SettingsHome, forward: false);
        return true;
    }

    private void SettingsBreadcrumb_ItemClicked(BreadcrumbBar sender, BreadcrumbBarItemClickedEventArgs args)
    {
        if (args.Index == 0 && TryGoBack())
        {
            SettingsBreadcrumb.Focus(FocusState.Programmatic);
        }
    }

    private void SettingsCategory_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string category })
        {
            return;
        }

        FrameworkElement target = GetCategoryPanel(category);
        activeCategory = category;
        string categoryTitle = category switch
        {
            "general" => "General",
            "excalidraw" => "Excalidraw",
            "media" => "Media",
            "backups" => "Backups",
            "security" => "Security",
            "storage" => "Connected storage",
            "ai" => "AI",
            "fonts" => "Fonts",
            "about" => "About",
            _ => "Settings",
        };
        SettingsBreadcrumb.ItemsSource = new[] { "Settings", categoryTitle };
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

        (SettingsCategoryMessageTitle.Text, SettingsCategoryIcon.Glyph) = category switch
        {
            "media" => ("Media preferences", "\uEB9F"),
            "backups" => ("Backup preferences", "\uE81C"),
            "security" => ("Security preferences", "\uEA18"),
            "ai" => ("AI preferences", "\uE945"),
            "fonts" => ("Font preferences", "\uE8D2"),
            _ => ("Preferences", "\uE713"),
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
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);
        var visual = ElementCompositionPreview.GetElementVisual(element);
        var compositor = visual.Compositor;
        var easing = compositor.CreateCubicBezierEasingFunction(
            new Vector2(0.1f, 0.9f),
            new Vector2(0.2f, 1f));

        var translation = compositor.CreateVector3KeyFrameAnimation();
        translation.InsertKeyFrame(
            0,
            new Vector3(forward ? 24 : -24, 0, 0));
        translation.InsertKeyFrame(1, Vector3.Zero, easing);
        translation.Duration = TimeSpan.FromMilliseconds(180);

        var opacity = compositor.CreateScalarKeyFrameAnimation();
        opacity.InsertKeyFrame(0, 0.25f);
        opacity.InsertKeyFrame(1, 1, easing);
        opacity.Duration = TimeSpan.FromMilliseconds(150);

        // Offset belongs to XAML layout; animate relative to that position.
        visual.StartAnimation("Translation", translation);
        visual.StartAnimation("Opacity", opacity);
    }
}

public sealed class ThemeChangedEventArgs(string theme) : EventArgs
{
    public string Theme { get; } = theme;
}
