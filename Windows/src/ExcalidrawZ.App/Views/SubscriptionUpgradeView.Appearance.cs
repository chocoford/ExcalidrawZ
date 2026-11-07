using ExcalidrawZ.Domain.Subscriptions;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace ExcalidrawZ.App.Views;

public sealed partial class SubscriptionUpgradeView
{
    private bool auroraAnimationsRunning;

    private FrameworkElement[] AuroraFields => [AuroraTopField, AuroraBottomField, AuroraCyanField, AuroraPinkField];

    private static Color PlanAccent(SubscriptionPlan plan) => plan switch
    {
        SubscriptionPlan.Starter => Color.FromArgb(255, 0, 131, 204),
        SubscriptionPlan.Pro => Color.FromArgb(255, 0, 33, 204),
        _ => Color.FromArgb(255, 204, 0, 171),
    };

    private static Color WithAlpha(Color color, byte alpha) => Color.FromArgb(alpha, color.R, color.G, color.B);

    private Viewbox CreateFeatureIcon(string featureId)
    {
        string data = featureId switch
        {
            "workspace" => "M20,13 A8,8 0 1 1 11,4 M11,16 L12,12 L20,4 L23,7 L15,15 Z M18,6 L21,9",
            "collaboration" => "M9,4 A3,3 0 1 0 9,10 A3,3 0 1 0 9,4 M3,20 V17 C3,12 15,12 15,17 V20 M16,5 C21,4 21,11 16,10 M18,14 C22,14 23,17 22,20",
            "presentation" => "M7,3 H19 A2,2 0 0 1 21,5 V17 M5,6 H16 A2,2 0 0 1 18,8 V19 A2,2 0 0 1 16,21 H5 A2,2 0 0 1 3,19 V8 A2,2 0 0 1 5,6 Z",
            "mcp" => "M5,3 H19 V9 H5 Z M5,15 H19 V21 H5 Z M8,6 H8.1 M8,18 H8.1 M11,6 H16 M11,18 H16 M12,9 V15",
            "extra-high" => "M9,21 V17 C5,17 3,14 3,10 C3,6 6,3 11,3 C15,3 18,6 18,10 L21,14 H18 V19 H14 V22 M8,7 C5,8 6,11 8,11 M11,6 V13 M14,7 C17,8 16,11 14,11 M8,14 C8,12 11,11 14,13",
            _ => "M12,2 L15,9 L22,12 L15,15 L12,22 L9,15 L2,12 L9,9 Z M19,2 V6 M17,4 H21",
        };
        // Constant vector geometry keeps the macOS-style feature symbols sharp
        // at every scale without relying on unrelated font glyph code points.
        var shape = (Microsoft.UI.Xaml.Shapes.Path)XamlReader.Load(
            $"<Path xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Data='{data}' StrokeThickness='1.6' StrokeStartLineCap='Round' StrokeEndLineCap='Round' StrokeLineJoin='Round' />");
        shape.Stroke = new AccessibilitySettings().HighContrast ? ThemeBrush("TextFillColorPrimaryBrush") :
            new LinearGradientBrush
            {
                StartPoint = new(0, 0), EndPoint = new(1, 1),
                GradientStops =
                {
                    new() { Offset = 0, Color = new UISettings().GetColorValue(UIColorType.Accent) },
                    new() { Offset = 1, Color = Color.FromArgb(255, 218, 73, 190) },
                },
            };
        Grid canvas = new() { Width = 24, Height = 24 }; canvas.Children.Add(shape);
        return new() { Width = 24, Height = 24, VerticalAlignment = VerticalAlignment.Top, Child = canvas, IsHitTestVisible = false };
    }

    private Brush PlanFill(Color accent, bool selected)
    {
        if (new AccessibilitySettings().HighContrast) return ThemeBrush("ControlFillColorDefaultBrush");
        bool dark = ActualTheme == ElementTheme.Dark;
        return new LinearGradientBrush
        {
            StartPoint = new(0, 0), EndPoint = new(1, 1),
            GradientStops =
            {
                new() { Offset = 0, Color = WithAlpha(accent, selected ? (byte)52 : (byte)25) },
                new() { Offset = 1, Color = Color.FromArgb(dark ? (byte)14 : (byte)175, 255, 255, 255) },
            },
        };
    }

    private Brush PlanStroke(Color accent, bool selected)
    {
        if (new AccessibilitySettings().HighContrast)
            return ThemeBrush(selected ? "SystemControlHighlightAccentBrush" : "TextFillColorPrimaryBrush");
        bool dark = ActualTheme == ElementTheme.Dark;
        if (!selected) return new SolidColorBrush(dark ? Color.FromArgb(32, 255, 255, 255) : Color.FromArgb(105, 255, 255, 255));
        return new LinearGradientBrush
        {
            StartPoint = new(0, 0), EndPoint = new(1, 1),
            GradientStops =
            {
                new() { Offset = 0, Color = Color.FromArgb(dark ? (byte)140 : (byte)230, 255, 255, 255) },
                new() { Offset = 0.5, Color = WithAlpha(accent, 235) },
                new() { Offset = 1, Color = Color.FromArgb(140, 255, 64, 191) },
            },
        };
    }

    private void UpdateAurora()
    {
        if (isDisposed || !IsLoaded) return;
        bool highContrast = new AccessibilitySettings().HighContrast;
        AuroraLayer.Visibility = highContrast ? Visibility.Collapsed : Visibility.Visible;
        if (highContrast || !AnimationsEnabled()) { ReleaseAurora(); return; }
        if (auroraAnimationsRunning) return;
        // The brushes belong to measured XAML borders. Their color remains
        // visible before animation starts and when system motion is disabled.
        int index = 0;
        foreach (FrameworkElement field in AuroraFields)
        {
            var visual = ElementCompositionPreview.GetElementVisual(field);
            ScalarKeyFrameAnimation breathe = visual.Compositor.CreateScalarKeyFrameAnimation();
            breathe.Duration = TimeSpan.FromSeconds(32 + index++ * 5);
            breathe.IterationBehavior = AnimationIterationBehavior.Forever;
            breathe.InsertKeyFrame(0, 1);
            breathe.InsertKeyFrame(0.5f, 0.85f);
            breathe.InsertKeyFrame(1, 1);
            visual.StartAnimation("Opacity", breathe);
        }
        auroraAnimationsRunning = true;
    }

    private void ReleaseAurora()
    {
        if (!auroraAnimationsRunning) return;
        foreach (FrameworkElement field in AuroraFields)
        {
            var visual = ElementCompositionPreview.GetElementVisual(field);
            visual.StopAnimation("Opacity"); visual.Opacity = 1;
        }
        auroraAnimationsRunning = false;
    }

    private static bool AnimationsEnabled() => !new AccessibilitySettings().HighContrast && new UISettings().AnimationsEnabled;
}
