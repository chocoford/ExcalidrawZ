using System.Globalization;
using System.Text.Json.Nodes;
using ExcalidrawZ.Domain.Preferences;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace ExcalidrawZ.App.Views;

public sealed class DrawingSettingsPanel : UserControl
{
    private readonly StackPanel panel = new() { Spacing = 20 };
    private JsonObject settings = new();
    private readonly string? property;

    public event EventHandler<DrawingSettingsChangedEventArgs>? SettingsChanged;

    public DrawingSettingsPanel() : this(null) { }

    internal DrawingSettingsPanel(string? property)
    {
        this.property = property;
        if (property is not null) panel.Spacing = 12;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        Content = panel;
        Rebuild();
    }

    public JsonObject Settings => (JsonObject)settings.DeepClone();

    public void SetSettings(JsonObject value)
    {
        settings = AppPreferences.SelectDrawingSettings(value);
        Rebuild();
    }

    private void Rebuild()
    {
        panel.Children.Clear();
        if (property is "startArrowhead" or "endArrowhead")
        {
            panel.Children.Add(ArrowheadChoices("currentItem" + char.ToUpperInvariant(property[0]) + property[1..],
                property == "startArrowhead" ? "none" : "arrow", property == "startArrowhead", _ => { }));
            return;
        }
        StackPanel? fillSection = null;
        AddField("strokeColor", AppText.Get("Stroke_1582a13"), () => ColorOptions("currentItemStrokeColor", "#1e1e1e",
            ["#1e1e1e", "#e03131", "#2f9e44", "#1971c2", "#f08c00"]));
        AddField("backgroundColor", AppText.Get("Background_ea2b8a8"), () => ColorOptions("currentItemBackgroundColor", "transparent",
            ["transparent", "#ffc9c9", "#b2f2bb", "#a5d8ff", "#ffec99"], () =>
            {
                if (fillSection is not null)
                {
                    fillSection.Visibility = Value("currentItemBackgroundColor", "transparent") == "transparent"
                        ? Visibility.Collapsed : Visibility.Visible;
                }
            }));
        AddField("fontFamily", AppText.Get("FontFamily_119ef3f"), () => Options("currentItemFontFamily", "5",
            [("5", AppText.Get("HandDrawn_3b67e6f"), "font-hand"), ("6", AppText.Get("Normal_a7248ee"), "font-normal"), ("8", AppText.Get("Code_340f463"), "font-code")],
            numeric: true));
        AddField("fontSize", AppText.Get("FontSize_6d784d9"), () => Options("currentItemFontSize", "20",
            property is null ? [("16", AppText.Get("Small_5263293"), "S"), ("20", AppText.Get("Medium_8e588cd"), "M"), ("28", AppText.Get("Large_ab80540"), "L"), ("36", AppText.Get("ExtraLarge_cc16912"), "XL")]
                : [("16", "16", "16"), ("20", "20", "20"), ("28", "28", "28"), ("36", "36", "36")],
            numeric: true));
        AddField("textAlign", AppText.Get("TextAlignment_9a5e5af"), () => Options("currentItemTextAlign", "left",
            [("left", AppText.Get("Left_58eb903"), "align-left"), ("center", AppText.Get("Center_d946067"), "align-center"), ("right", AppText.Get("Right_883361d"), "align-right")]));
        fillSection = AddField("fillStyle", AppText.Get("Fill_033955d"), () => Options("currentItemFillStyle", "solid",
            [("hachure", AppText.Get("Hachure_597217a"), "fill-hachure"), ("cross-hatch", AppText.Get("CrossHatch_85ba1d2"), "fill-cross"), ("solid", AppText.Get("Solid_b8b311b"), "fill-solid")]));
        fillSection.Visibility = property is null && Value("currentItemBackgroundColor", "transparent") == "transparent"
            ? Visibility.Collapsed : Visibility.Visible;
        AddField("strokeWidthKey", AppText.Get("StrokeWidth_facec26"), () => Options("currentItemStrokeWidthKey", "medium",
            [("thin", AppText.Get("Thin_da68daa"), "width-thin"), ("medium", AppText.Get("Medium_8e588cd"), "width-medium"), ("bold", AppText.Get("Bold_94fee62"), "width-bold")]));
        AddField("strokeVariability", AppText.Get("Pressure_1f8407f"), () => Options("currentItemStrokeVariability", "constant",
            [("constant", AppText.Get("Constant_8ab253e"), "pressure-constant"), ("variable", AppText.Get("Variable_e57e998"), "pressure-variable")]));
        AddField("strokeStyle", AppText.Get("StrokeStyle_4e16711"), () => Options("currentItemStrokeStyle", "solid",
            [("solid", AppText.Get("Solid_b8b311b"), "stroke-solid"), ("dashed", AppText.Get("Dashed_2fe14ad"), "stroke-dashed"), ("dotted", AppText.Get("Dotted_be454f3"), "stroke-dotted")]));
        AddField("roughness", AppText.Get("Sloppiness_c1ee4e7"), () => Options("currentItemRoughness", "1",
            [("0", AppText.Get("Architect_861eea3"), "rough-0"), ("1", AppText.Get("Artist_1d3981b"), "rough-1"), ("2", AppText.Get("Cartoonist_a358aff"), "rough-2")],
            numeric: true));
        AddField("roundness", AppText.Get("Edges_658b158"), () => Options("currentItemRoundness", "round",
            [("sharp", AppText.Get("Sharp_1a3c4b3"), "edge-sharp"), ("round", AppText.Get("Round_cd9558a"), "edge-round")]));
        AddField("arrowType", AppText.Get("ArrowType_992aae7"), () => Options("currentItemArrowType", "sharp",
            [("sharp", AppText.Get("Sharp_1a3c4b3"), "arrow-sharp"), ("round", AppText.Get("Round_cd9558a"), "arrow-round"), ("elbow", AppText.Get("Elbow_45bd315"), "arrow-elbow")]));

        StackPanel heads = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
        heads.Children.Add(ArrowheadButton("currentItemStartArrowhead", "none", reverse: true));
        heads.Children.Add(ArrowheadButton("currentItemEndArrowhead", "arrow", reverse: false));
        AddField("arrowheads", AppText.Get("Arrowheads_2d5a31e"), () => heads);

        StackPanel opacity = new() { Spacing = 4 };
        Slider slider = new()
        {
            Minimum = 0,
            Maximum = 100,
            StepFrequency = 1,
            Value = double.TryParse(Value("currentItemOpacity", "100"), CultureInfo.InvariantCulture, out double value)
                ? Math.Clamp(value, 0, 100) : 100,
        };
        AutomationProperties.SetName(slider, AppText.Get("Opacity_6062652"));
        slider.ValueChanged += (_, args) => settings["currentItemOpacity"] = Math.Round(args.NewValue);
        slider.ManipulationCompleted += (_, _) => NotifyChanged();
        slider.AddHandler(PointerReleasedEvent, new PointerEventHandler((_, _) => NotifyChanged()), true);
        slider.KeyUp += (_, _) => NotifyChanged();
        slider.LostFocus += (_, _) => NotifyChanged();
        opacity.Children.Add(slider);
        Grid limits = new();
        limits.Children.Add(new TextBlock { Text = "0", FontSize = 12 });
        limits.Children.Add(new TextBlock
        {
            Text = "100",
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Right,
        });
        opacity.Children.Add(limits);
        if (property is not null)
        {
            opacity.Width = 220;
            TextBlock valueLabel = new() { Text = Math.Round(slider.Value).ToString(CultureInfo.InvariantCulture), HorizontalAlignment = HorizontalAlignment.Right };
            limits.Children.Clear(); limits.Children.Add(valueLabel);
            slider.ValueChanged += (_, args) => valueLabel.Text = Math.Round(args.NewValue).ToString(CultureInfo.InvariantCulture);
        }
        AddField("opacity", AppText.Get("Opacity_6062652"), () => opacity);
    }

    private StackPanel AddField(string key, string title, Func<UIElement> content)
    {
        StackPanel field = new() { Spacing = 8 };
        if (property is not null && property != key && !(key == "opacity" && property is "strokeColor" or "backgroundColor")) return field;
        if (property is null) field.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 13,
            FontWeight = Microsoft.UI.Text.FontWeights.Medium,
        });
        field.Children.Add(content());
        panel.Children.Add(field);
        return field;
    }

    private string Value(string key, string fallback) => settings.ContainsKey(key)
        ? settings[key]?.ToString() ?? "none" : fallback;

    private StackPanel Options(
        string key,
        string fallback,
        (string Id, string Label, string Icon)[] options,
        bool numeric = false)
    {
        StackPanel group = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
        List<ToggleButton> buttons = [];
        foreach ((string id, string label, string icon) in options)
        {
            ToggleButton button = new()
            {
                Style = Resource<Style>("DrawingOptionStyle"),
                Content = DrawingIcon(icon),
                IsChecked = Value(key, fallback) == id,
            };
            AutomationProperties.SetName(button, label);
            ToolTipService.SetToolTip(button, label);
            button.Click += (_, _) =>
            {
                foreach (ToggleButton other in buttons)
                {
                    other.IsChecked = ReferenceEquals(other, button);
                }
                settings[key] = numeric
                    ? JsonValue.Create(double.Parse(id, CultureInfo.InvariantCulture))
                    : JsonValue.Create(id);
                if (key == "currentItemStrokeWidthKey")
                {
                    settings.Remove("currentItemStrokeWidth");
                }
                NotifyChanged();
            };
            buttons.Add(button);
            group.Children.Add(button);
        }
        return group;
    }

    private StackPanel ColorOptions(string key, string fallback, string[] colors, Action? changed = null)
    {
        StackPanel group = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
        List<ToggleButton> quickPicks = [];
        string selected = Value(key, fallback);
        Button custom = new()
        {
            Style = Resource<Style>("DrawingColorButtonStyle"),
            Content = ColorSwatch(selected),
        };
        ColorPicker picker = new() { IsAlphaEnabled = false, IsMoreButtonVisible = false, MaxWidth = 300 };
        if (ParseColor(selected) is Windows.UI.Color color)
        {
            picker.Color = color;
        }
        bool syncingColor = false;
        foreach (string pick in colors)
        {
            ToggleButton button = new()
            {
                Style = Resource<Style>("DrawingOptionStyle"),
                Content = ColorSwatch(pick),
                Tag = pick,
                IsChecked = pick == selected,
            };
            AutomationProperties.SetName(button, pick);
            ToolTipService.SetToolTip(button, pick);
            button.Click += (_, _) => Select(pick);
            quickPicks.Add(button);
            group.Children.Add(button);
        }
        group.Children.Add(new Border
        {
            Width = 1,
            Height = 28,
            Background = Resource<Brush>("DividerStrokeColorDefaultBrush"),
        });
        StackPanel flyoutContent = new() { Spacing = 8 };
        flyoutContent.Children.Add(picker);
        if (key == "currentItemBackgroundColor")
        {
            Button transparent = new() { Content = AppText.Get("Transparent_aac7e89") };
            transparent.Click += (_, _) => Select("transparent");
            flyoutContent.Children.Add(transparent);
        }
        custom.Flyout = new Flyout { Content = flyoutContent };
        AutomationProperties.SetName(custom, AppText.Get("CustomColor_a5f69a1"));
        ToolTipService.SetToolTip(custom, AppText.Get("CustomColor_a5f69a1"));
        group.Children.Add(custom);
        picker.ColorChanged += (_, args) =>
        {
            if (!syncingColor)
            {
                Select($"#{args.NewColor.R:x2}{args.NewColor.G:x2}{args.NewColor.B:x2}");
            }
        };
        return group;

        void Select(string value)
        {
            settings[key] = value;
            foreach (ToggleButton button in quickPicks)
            {
                button.IsChecked = (string)button.Tag == value;
            }
            custom.Content = ColorSwatch(value);
            syncingColor = true;
            if (ParseColor(value) is Windows.UI.Color current)
            {
                picker.Color = current;
            }
            syncingColor = false;
            changed?.Invoke();
            NotifyChanged();
        }
    }

    private Button ArrowheadButton(string key, string fallback, bool reverse)
    {
        Button button = new()
        {
            Style = Resource<Style>("DrawingColorButtonStyle"),
            Content = ArrowheadIcon(Value(key, fallback), reverse),
        };
        string title = reverse ? AppText.Get("StartArrowhead_dc34df1") : AppText.Get("EndArrowhead_f1e4223");
        AutomationProperties.SetName(button, title);
        ToolTipService.SetToolTip(button, title);
        Flyout flyout = new();
        flyout.Content = ArrowheadChoices(key, fallback, reverse, id => { button.Content = ArrowheadIcon(id, reverse); flyout.Hide(); });
        button.Flyout = flyout;
        return button;
    }

    private Grid ArrowheadChoices(string key, string fallback, bool reverse, Action<string> selectedValue)
    {
        (string Id, string Label)[] options =
        [
            ("none", "None"), ("arrow", "Arrow"), ("bar", "Bar"),
            ("triangle", "Triangle"), ("diamond", "Diamond"), ("circle", "Circle"),
            ("circle_outline", "Circle outline"), ("triangle_outline", "Triangle outline"),
            ("diamond_outline", "Diamond outline"), ("cardinality_one", "One"),
            ("cardinality_many", "Many"), ("cardinality_one_or_many", "One or many"),
            ("cardinality_exactly_one", "Exactly one"), ("cardinality_zero_or_one", "Zero or one"),
            ("cardinality_zero_or_many", "Zero or many"),
        ];
        string selected = Value(key, fallback);
        if (!options.Any(option => option.Id == selected))
        {
            selected = fallback;
        }
        Grid choices = new() { ColumnSpacing = 8, RowSpacing = 8 };
        for (int index = 0; index < 5; index++)
        {
            choices.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        }
        for (int index = 0; index < 3; index++)
        {
            choices.RowDefinitions.Add(new() { Height = GridLength.Auto });
        }
        List<ToggleButton> toggles = [];
        for (int index = 0; index < options.Length; index++)
        {
            (string id, string label) = options[index];
            ToggleButton toggle = new()
            {
                Style = Resource<Style>("DrawingOptionStyle"),
                Content = ArrowheadIcon(id, reverse),
                IsChecked = selected == id,
                Tag = id,
            };
            AutomationProperties.SetName(toggle, label);
            ToolTipService.SetToolTip(toggle, label);
            Grid.SetColumn(toggle, index % 5);
            Grid.SetRow(toggle, index / 5);
            toggle.Click += (_, _) =>
            {
                settings[key] = id == "none" ? null : JsonValue.Create(id);
                foreach (ToggleButton other in toggles)
                {
                    other.IsChecked = ReferenceEquals(other, toggle);
                }
                NotifyChanged();
                selectedValue(id);
            };
            toggles.Add(toggle);
            choices.Children.Add(toggle);
        }
        return choices;
    }

    internal static UIElement ArrowheadIcon(string id, bool reverse)
    {
        UIElement icon = DrawingIcon($"head-{id}");
        if (reverse)
        {
            icon.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
            icon.RenderTransform = new ScaleTransform { ScaleX = -1 };
        }
        return icon;
    }

    private void NotifyChanged() =>
        SettingsChanged?.Invoke(this, new DrawingSettingsChangedEventArgs(Settings));

    private static T Resource<T>(string key) => (T)Application.Current.Resources[key];

    internal static UIElement DrawingIcon(string id)
    {
        if (id is "S" or "M" or "L" or "XL" or "16" or "20" or "28" or "36")
        {
            return new TextBlock { Text = id, FontSize = 13 };
        }
        return (UIElement)Resource<DataTemplate>($"DrawingIcon.{id}").LoadContent();
    }

    internal static Grid ColorSwatch(string color)
    {
        Grid swatch = new() { Width = 20, Height = 20 };
        if (ParseColor(color) is Windows.UI.Color value)
        {
            swatch.Background = new SolidColorBrush(value);
        }
        else
        {
            for (int row = 0; row < 4; row++)
            {
                for (int column = 0; column < 4; column++)
                {
                    swatch.Children.Add(new Border
                    {
                        Width = 5,
                        Height = 5,
                        HorizontalAlignment = HorizontalAlignment.Left,
                        VerticalAlignment = VerticalAlignment.Top,
                        Margin = new Thickness(column * 5, row * 5, 0, 0),
                        Background = new SolidColorBrush((row + column) % 2 == 0
                            ? Microsoft.UI.Colors.White : Microsoft.UI.Colors.LightGray),
                    });
                }
            }
        }
        return swatch;
    }

    private static Windows.UI.Color? ParseColor(string value)
    {
        if (value.Length != 7 || value[0] != '#' ||
            !uint.TryParse(value.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint rgb))
        {
            return null;
        }
        return Microsoft.UI.ColorHelper.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    }
}

public sealed class DrawingSettingsChangedEventArgs(JsonObject settings) : EventArgs
{
    public JsonObject Settings { get; } = settings;
}
