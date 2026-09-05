using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace ExcalidrawZ.App.Views;

public sealed partial class WhatsNewView : UserControl
{
    public WhatsNewView()
    {
        InitializeComponent();
        Loaded += WhatsNewView_Loaded;
        ActualThemeChanged += WhatsNewView_ActualThemeChanged;
    }

    private void WhatsNewView_Loaded(object sender, RoutedEventArgs e)
    {
        UpdateThemeArtwork();
    }

    private void WhatsNewView_ActualThemeChanged(FrameworkElement sender, object args)
    {
        UpdateThemeArtwork();
    }

    private void UpdateThemeArtwork()
    {
        bool isDark = ActualTheme == ElementTheme.Dark;
        CoverImage.Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(
            new Uri(isDark
                ? "ms-appx:///Assets/WhatsNew/cover-dark.png"
                : "ms-appx:///Assets/WhatsNew/cover-light.png"));
        var backgroundColor = isDark
            ? ColorHelper.FromArgb(255, 32, 32, 32)
            : ColorHelper.FromArgb(255, 243, 243, 243);
        var transparentBackgroundColor = isDark
            ? ColorHelper.FromArgb(0, 32, 32, 32)
            : ColorHelper.FromArgb(0, 243, 243, 243);
        CoverFadeStop.Color = backgroundColor;
        CoverLeadingFadeStop.Color = backgroundColor;
        CoverBottomTransparentStop.Color = transparentBackgroundColor;
        CoverLeadingTransparentStop.Color = transparentBackgroundColor;
    }
}
