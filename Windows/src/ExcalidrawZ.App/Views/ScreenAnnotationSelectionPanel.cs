using System.Numerics;
using System.Text.Json.Nodes;
using ExcalidrawZ.Canvas.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace ExcalidrawZ.App.Views;

/// <summary>Contextual element properties, matching the macOS annotation selection HUD.</summary>
internal sealed class ScreenAnnotationSelectionPanel : UserControl
{
    private readonly StackPanel buttons = new() { Orientation = Orientation.Horizontal, Spacing = 4 };
    private readonly Dictionary<string, Button> controls = new(StringComparer.Ordinal);
    private AnnotationSelection? selection;
    private JsonObject settings = new();
    private Flyout? openFlyout;
    private Button? openButton;

    internal event EventHandler<AnnotationPropertiesChangedEventArgs>? PropertiesChanged;
    internal event EventHandler? PopoverClosed;
    internal bool IsPopoverOpen => openFlyout?.IsOpen == true;
    internal IReadOnlyCollection<string> PropertyNames => controls.Keys;

    internal ScreenAnnotationSelectionPanel()
    {
        HorizontalAlignment = HorizontalAlignment.Left; VerticalAlignment = VerticalAlignment.Top;
        Content = new Border
        {
            Padding = new Thickness(8), CornerRadius = new CornerRadius(16),
            Background = Resource<Brush>("SolidBackgroundFillColorBaseBrush"),
            BorderBrush = Resource<Brush>("CardStrokeColorDefaultBrush"), BorderThickness = new Thickness(1),
            Shadow = new ThemeShadow(), Translation = new Vector3(0, 0, 24),
            Child = new ScrollViewer { Content = buttons, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled },
        };
    }

    internal void SetSelection(AnnotationSelection value)
    {
        bool rebuild = selection?.SelectionKey != value.SelectionKey || selection.Kind != value.Kind;
        selection = value;
        settings = (JsonObject)value.Settings.DeepClone();
        if (rebuild)
        {
            CloseOpenFlyout(); controls.Clear(); buttons.Children.Clear();
            foreach (string property in AnnotationSelection.Controls(value.Kind))
            {
                Button button = new()
                {
                    Width = 36, Height = 36, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0),
                    CornerRadius = new CornerRadius(18),
                };
                string title = Title(property);
                AutomationProperties.SetName(button, title); ToolTipService.SetToolTip(button, title);
                button.Click += (_, _) => OpenProperty(property, button);
                controls.Add(property, button); buttons.Children.Add(button);
            }
        }
        RefreshLabels();
    }

    internal bool CloseOpenFlyout()
    {
        if (!IsPopoverOpen) return false;
        openFlyout!.Hide(); return true;
    }

    private void OpenProperty(string property, Button button)
    {
        if (selection is not { } target) return;
        if (ReferenceEquals(openButton, button) && IsPopoverOpen) { CloseOpenFlyout(); return; }
        CloseOpenFlyout();
        DrawingSettingsPanel editor = new(property);
        editor.SetSettings(settings);
        JsonObject baseline = editor.Settings;
        Flyout flyout = new()
        {
            Content = editor, Placement = FlyoutPlacementMode.Top,
            FlyoutPresenterStyle = new Style(typeof(FlyoutPresenter))
            {
                Setters = { new Setter(PaddingProperty, new Thickness(12)), new Setter(CornerRadiusProperty, new CornerRadius(12)) },
            },
        };
        editor.SettingsChanged += (_, args) =>
        {
            // A delayed popover callback must never modify a different selection.
            if (selection?.SelectionKey != target.SelectionKey) return;
            JsonObject changes = new();
            foreach (var (key, node) in args.Settings)
                if (!JsonNode.DeepEquals(node, baseline[key])) changes[key] = node?.DeepClone();
            baseline = (JsonObject)args.Settings.DeepClone();
            if (changes.Count == 0) return;
            foreach (var (key, node) in changes) settings[key] = node?.DeepClone();
            RefreshLabels();
            PropertiesChanged?.Invoke(this, new(target, changes));
        };
        openFlyout = flyout; openButton = button;
        button.Style = Resource<Style>("AccentButtonStyle");
        flyout.Closed += (_, _) =>
        {
            if (ReferenceEquals(openFlyout, flyout) || !ReferenceEquals(openButton, button)) button.ClearValue(StyleProperty);
            if (!ReferenceEquals(openFlyout, flyout)) return;
            openFlyout = null; openButton = null;
            PopoverClosed?.Invoke(this, EventArgs.Empty);
        };
        flyout.ShowAt(button);
    }

    private void RefreshLabels()
    {
        foreach (var (property, button) in controls) button.Content = PropertyIcon(property);
    }

    private UIElement PropertyIcon(string property)
    {
        string Value(string fallback) => settings["currentItem" + char.ToUpperInvariant(property[0]) + property[1..]]?.ToString() ?? fallback;
        string Icon() => property switch
        {
            "fillStyle" => Value("solid") switch { "hachure" => "fill-hachure", "cross-hatch" => "fill-cross", _ => "fill-solid" },
            "strokeWidthKey" => "width-" + Value("medium"), "strokeStyle" => "stroke-" + Value("solid"),
            "roughness" => "rough-" + Value("1"), "roundness" => "edge-" + Value("round"),
            "strokeVariability" => "pressure-" + Value("constant"), "arrowType" => "arrow-" + Value("sharp"),
            "fontFamily" => Value("5") switch { "6" => "font-normal", "8" => "font-code", _ => "font-hand" },
            "textAlign" => "align-" + Value("left"), _ => throw new InvalidOperationException(),
        };
        if (property is "strokeColor" or "backgroundColor")
        {
            var swatch = DrawingSettingsPanel.ColorSwatch(Value(property == "strokeColor" ? "#1e1e1e" : "transparent"));
            return new Viewbox { Width = 16, Height = 16, Child = swatch };
        }
        if (property == "fontSize") return new TextBlock { Text = Value("20"), FontSize = 13 };
        if (property is "startArrowhead" or "endArrowhead")
            return DrawingSettingsPanel.ArrowheadIcon(Value("none"), property == "startArrowhead");
        if (property == "opacity") return new FontIcon { Glyph = "\uE793", FontSize = 20 };
        return DrawingSettingsPanel.DrawingIcon(Icon());
    }

    private static string Title(string property) => property switch
    {
        "strokeColor" => "Stroke", "backgroundColor" => "Background", "fillStyle" => "Fill", "strokeWidthKey" => "Stroke width",
        "strokeVariability" => "Pressure", "strokeStyle" => "Stroke style", "roughness" => "Sloppiness", "roundness" => "Edges",
        "arrowType" => "Arrow type", "startArrowhead" => "Start arrowhead", "endArrowhead" => "End arrowhead",
        "fontFamily" => "Font family", "fontSize" => "Font size", "textAlign" => "Text alignment", _ => "Opacity",
    };

    private static T Resource<T>(string name) => (T)Application.Current.Resources[name];
}

internal sealed class AnnotationPropertiesChangedEventArgs(AnnotationSelection selection, JsonObject settings) : EventArgs
{
    internal AnnotationSelection Selection { get; } = selection;
    internal JsonObject Settings { get; } = settings;
}
