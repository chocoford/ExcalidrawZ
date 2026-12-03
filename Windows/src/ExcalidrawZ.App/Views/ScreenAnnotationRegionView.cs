using ExcalidrawZ.Domain.Documents;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace ExcalidrawZ.App.Views;

/// <summary>Live capture mask. Only its border and handles intercept drawing input.</summary>
internal sealed class ScreenAnnotationRegionView : Microsoft.UI.Xaml.Controls.Canvas
{
    private readonly Rectangle[] masks = Enumerable.Range(0, 4).Select(_ => new Rectangle { Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(117, 0, 0, 0)), IsHitTestVisible = false }).ToArray();
    private readonly Rectangle outline = new() { Stroke = new SolidColorBrush(Microsoft.UI.Colors.White), StrokeThickness = 1.5, StrokeDashArray = [7, 5], IsHitTestVisible = false };
    private readonly Dictionary<string, Thumb> handles = [], borders = [];
    private ScreenAnnotationViewportArea selection, start;
    private double dx, dy;
    internal event Action<ScreenAnnotationViewportArea>? SelectionChanged;
    internal event Action? InteractionStarted, InteractionCompleted;
    internal ScreenAnnotationRegionView()
    {
        foreach (var mask in masks) Children.Add(mask); Children.Add(outline);
        foreach (string edge in new[] { "n", "e", "s", "w" }) { var thumb = CreateThumb("move", InputSystemCursorShape.SizeAll); borders.Add(edge, thumb); Children.Add(thumb); }
        foreach (string name in new[] { "nw", "n", "ne", "e", "se", "s", "sw", "w" })
        {
            var cursor = name is "nw" or "se" ? InputSystemCursorShape.SizeNorthwestSoutheast : name is "ne" or "sw" ? InputSystemCursorShape.SizeNortheastSouthwest
                : name is "n" or "s" ? InputSystemCursorShape.SizeNorthSouth : InputSystemCursorShape.SizeWestEast;
            var thumb = CreateThumb(name, cursor); thumb.Width = thumb.Height = 32; handles.Add(name, thumb); Children.Add(thumb);
            Ellipse anchor = new() { Width = 14, Height = 14, Stroke = new SolidColorBrush(Microsoft.UI.Colors.White), StrokeThickness = 2,
                Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(72, 0, 0, 0)), IsHitTestVisible = false, Tag = name }; Children.Add(anchor);
        }
        SizeChanged += (_, _) => { if (ActualWidth > 0 && ActualHeight > 0) SetSelection(selection, publish: true); };
    }
    private Thumb CreateThumb(string handle, InputSystemCursorShape cursor)
    {
        Thumb thumb = new()
        {
            Template = (ControlTemplate)XamlReader.Load("<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='Thumb'><Grid Background='Transparent'/></ControlTemplate>")
        };
        thumb.PointerEntered += (_, _) => ProtectedCursor = InputSystemCursor.Create(cursor);
        thumb.PointerExited += (_, _) => ProtectedCursor = null;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(thumb, handle == "move" ? "Move capture area" : "Resize capture area " + handle);
        thumb.DragStarted += (_, _) => { start = selection; dx = dy = 0; InteractionStarted?.Invoke(); };
        thumb.DragDelta += (_, args) => { dx += args.HorizontalChange; dy += args.VerticalChange; SetSelection(ScreenAnnotationRegionGeometry.Drag(start, handle, dx, dy, ActualWidth, ActualHeight), publish: true); };
        thumb.DragCompleted += (_, args) => { if (args.Canceled) SetSelection(start, publish: true); InteractionCompleted?.Invoke(); };
        return thumb;
    }
    internal void SetSelection(ScreenAnnotationViewportArea value, bool publish = false)
    {
        if (ActualWidth <= 0 || ActualHeight <= 0) { selection = value; return; }
        selection = ScreenAnnotationRegionGeometry.Clamp(value.Width > 0 ? value : ScreenAnnotationRegionGeometry.Initial(ActualWidth, ActualHeight), ActualWidth, ActualHeight);
        double x = selection.X, y = selection.Y, w = selection.Width, h = selection.Height;
        Place(masks[0], 0, 0, ActualWidth, y); Place(masks[1], 0, y + h, ActualWidth, ActualHeight - y - h);
        Place(masks[2], 0, y, x, h); Place(masks[3], x + w, y, ActualWidth - x - w, h);
        Place(outline, x, y, w, h);
        Place(borders["n"], x, y - 12, w, 24); Place(borders["s"], x, y + h - 12, w, 24);
        Place(borders["w"], x - 12, y, 24, h); Place(borders["e"], x + w - 12, y, 24, h);
        foreach (var (name, handle) in handles)
        {
            double cx = x + (name.Contains('w') ? 0 : name.Contains('e') ? w : w / 2), cy = y + (name.Contains('n') ? 0 : name.Contains('s') ? h : h / 2);
            Place(handle, cx - 16, cy - 16, 32, 32);
            var anchor = Children.OfType<Ellipse>().Single(ellipse => (string)ellipse.Tag == name); Place(anchor, cx - 7, cy - 7, 14, 14);
        }
        if (publish) SelectionChanged?.Invoke(selection);
    }
    private static void Place(FrameworkElement element, double x, double y, double width, double height)
    { SetLeft(element, x); SetTop(element, y); element.Width = Math.Max(0, width); element.Height = Math.Max(0, height); }
}
