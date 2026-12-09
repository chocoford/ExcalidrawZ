using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
namespace ExcalidrawZ.App.Views;
public sealed class CanvasViewerControls : UserControl
{
    private readonly StackPanel layout = new() { Spacing = 6 };
    private readonly ToggleButton follow = new(), pointer = new();
    private readonly Button color = new(), expansion = new();
    private readonly StackPanel quickPicks = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    private bool expanded, applying;
    internal bool FollowCamera { get; private set; } = true;
    internal bool PointerVisible { get; private set; } = true;
    internal string PointerColor { get; private set; } = "#ffa8a8";
    internal event Action? OptionsChanged;
    public CanvasViewerControls()
    {
        Content = layout;
        follow.Click += (_, _) => { if (!applying) { FollowCamera = follow.IsChecked == true; OptionsChanged?.Invoke(); } };
        pointer.Click += (_, _) => { if (!applying) { PointerVisible = pointer.IsChecked == true; OptionsChanged?.Invoke(); } };
        expansion.Click += (_, _) => { expanded = !expanded; Rebuild(); };
        foreach (string value in new[] { "#ffa8a8", "#ffe2a8", "#a8ffa8", "#a8e2ff", "#e2a8ff" })
        {
            Button swatch = new() { Width = 32, Height = 32, MinWidth = 0, Padding = new Thickness(4), CornerRadius = new CornerRadius(16), Content = Dot(value) };
            ToolTipService.SetToolTip(swatch, value);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(swatch, AppText.Format("ViewerSwatch", value));
            swatch.Click += (_, _) => SetColor(value); quickPicks.Children.Add(swatch);
        }
        ColorPicker picker = new() { Width = 260, IsAlphaEnabled = false };
        Flyout flyout = new() { Content = picker };
        flyout.Opening += (_, _) => { applying = true; picker.Color = Parse(PointerColor); applying = false; };
        picker.ColorChanged += (_, args) => { if (!applying) SetColor($"#{args.NewColor.R:x2}{args.NewColor.G:x2}{args.NewColor.B:x2}"); };
        color.Flyout = flyout; Rebuild();
    }
    internal void SetOptions(bool follows, bool visible, string value)
    {
        applying = true; FollowCamera = follows; PointerVisible = visible; PointerColor = value;
        follow.IsChecked = follows; pointer.IsChecked = visible; color.Content = Dot(value); applying = false;
    }
    private void SetColor(string value) { PointerColor = value; color.Content = Dot(value); OptionsChanged?.Invoke(); }
    private void Rebuild()
    {
        layout.Children.Clear(); layout.Orientation = expanded ? Orientation.Vertical : Orientation.Horizontal; layout.Width = expanded ? 260 : double.NaN;
        void Configure(ButtonBase button, string label, string glyph)
        {
            button.MinWidth = 0; button.Height = 36; button.Width = expanded ? 260 : 36; button.Padding = new Thickness(8);
            button.HorizontalContentAlignment = expanded ? HorizontalAlignment.Left : HorizontalAlignment.Center;
            StackPanel content = new() { Orientation = Orientation.Horizontal, Spacing = 12 }; content.Children.Add(new FontIcon { Glyph = glyph, FontSize = 16 });
            if (expanded) content.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
            button.Content = content; ToolTipService.SetToolTip(button, label); Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, label);
        }
        Configure(follow, AppText.Get("ViewerFollow"), "\uE81D");
        Configure(pointer, AppText.Get("ViewerShowPointer"), "\uE7C3");
        Configure(expansion, AppText.Get(expanded ? "ViewerCollapse" : "ViewerExpand"), expanded ? "\uE70E" : "\uE70D");
        color.Width = color.Height = 36; color.MinWidth = 0; color.Padding = new Thickness(8); color.Content = Dot(PointerColor);
        string customColor = AppText.Get("ViewerCustomColor");
        ToolTipService.SetToolTip(color, customColor); Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(color, customColor);
        if (expanded) layout.Children.Add(expansion);
        layout.Children.Add(follow); layout.Children.Add(pointer);
        if (expanded) { layout.Children.Add(new TextBlock { Text = AppText.Get("ViewerPointerColor"), Margin = new Thickness(8, 4, 0, 0) }); layout.Children.Add(quickPicks); }
        layout.Children.Add(color); if (!expanded) layout.Children.Add(expansion);
        follow.IsChecked = FollowCamera; pointer.IsChecked = PointerVisible;
    }
    private static Ellipse Dot(string value) => new() { Width = 18, Height = 18, Fill = new SolidColorBrush(Parse(value)) };
    private static Windows.UI.Color Parse(string value) => Windows.UI.Color.FromArgb(255, Convert.ToByte(value.Substring(1, 2), 16), Convert.ToByte(value.Substring(3, 2), 16), Convert.ToByte(value.Substring(5, 2), 16));
}
