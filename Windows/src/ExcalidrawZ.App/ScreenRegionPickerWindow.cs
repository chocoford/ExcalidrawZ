using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.Graphics;
using Windows.System;

namespace ExcalidrawZ.App;

internal sealed class ScreenRegionPickerWindow : Window
{
    private readonly Grid root = new();
    private readonly Microsoft.UI.Xaml.Controls.Canvas overlay = new() { Background = new SolidColorBrush(Windows.UI.Color.FromArgb(80, 0, 0, 0)) };
    private readonly Microsoft.UI.Xaml.Shapes.Rectangle selection = new() { Stroke = new SolidColorBrush(Microsoft.UI.Colors.White), StrokeThickness = 2, Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(15, 255, 255, 255)), IsHitTestVisible = false };
    private readonly TaskCompletionSource<RectInt32?> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Point? anchor;

    public ScreenRegionPickerWindow(DesktopCapture capture, BitmapImage image)
    {
        Title = AppText.Get("SelectAScreenRegionExcalidrawZ_e0f04f5");
        root.Children.Add(new Image { Source = image, Stretch = Stretch.Fill }); root.Children.Add(overlay); overlay.Children.Add(selection);
        root.Children.Add(new TextBlock { Text = AppText.Get("DragToSelectARegion_f6374b9"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White), Margin = new Thickness(24), FontSize = 18, IsHitTestVisible = false });
        overlay.PointerPressed += (_, args) => { if (!args.GetCurrentPoint(overlay).Properties.IsLeftButtonPressed) return; anchor = args.GetCurrentPoint(overlay).Position; overlay.CapturePointer(args.Pointer); args.Handled = true; };
        overlay.PointerMoved += (_, args) => { if (anchor is { } start) Draw(start, args.GetCurrentPoint(overlay).Position); };
        overlay.PointerReleased += (_, args) =>
        {
            if (anchor is not { } start) return;
            Point end = args.GetCurrentPoint(overlay).Position; overlay.ReleasePointerCapture(args.Pointer); anchor = null;
            double left = Math.Clamp(Math.Min(start.X, end.X), 0, overlay.ActualWidth), top = Math.Clamp(Math.Min(start.Y, end.Y), 0, overlay.ActualHeight);
            double right = Math.Clamp(Math.Max(start.X, end.X), 0, overlay.ActualWidth), bottom = Math.Clamp(Math.Max(start.Y, end.Y), 0, overlay.ActualHeight);
            if (right - left < 3 || bottom - top < 3) return;
            double sx = capture.Width / Math.Max(1, overlay.ActualWidth), sy = capture.Height / Math.Max(1, overlay.ActualHeight);
            completion.TrySetResult(new RectInt32((int)(left * sx), (int)(top * sy), (int)((right - left) * sx), (int)((bottom - top) * sy))); Close();
        };
        KeyboardAccelerator escape = new() { Key = VirtualKey.Escape }; escape.Invoked += (_, args) => { args.Handled = true; Close(); }; root.KeyboardAccelerators.Add(escape);
        Content = root; Closed += (_, _) => completion.TrySetResult(null);
        AppWindow.MoveAndResize(capture.Bounds); AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
    }
    public Task<RectInt32?> Selection => completion.Task;
    private void Draw(Point start, Point end)
    {
        Microsoft.UI.Xaml.Controls.Canvas.SetLeft(selection, Math.Min(start.X, end.X)); Microsoft.UI.Xaml.Controls.Canvas.SetTop(selection, Math.Min(start.Y, end.Y));
        selection.Width = Math.Abs(end.X - start.X); selection.Height = Math.Abs(end.Y - start.Y);
    }
}
