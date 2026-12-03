#if DEBUG
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using ExcalidrawZ.App.Views;
using ExcalidrawZ.Canvas.Input;
using ExcalidrawZ.Domain.Preferences;
using ExcalidrawZ.Domain.Documents;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;
using Windows.Graphics;

namespace ExcalidrawZ.App.Diagnostics;

/// <summary>Exercises the production XAML in a nonactivating window with an empty native drawing region.</summary>
internal static class ScreenAnnotationLayoutCheck
{
    internal static async Task RunAsync()
    {
        string reportPath = Path.Combine(AppContext.BaseDirectory, "annotation-toolbar-layout.json");
        Window? window = null;
        object report;
        nint foreground = GetForegroundWindow();
        try
        {
            window = new Window();
            nint handle = WinRT.Interop.WindowNative.GetWindowHandle(window);
            nint region = CreateRectRgn(0, 0, 0, 0);
            if (region == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            if (SetWindowRgn(handle, region, false) == 0)
            {
                int error = Marshal.GetLastWin32Error(); DeleteObject(region); throw new Win32Exception(error);
            }
            window.AppWindow.IsShownInSwitchers = false;
            window.AppWindow.MoveAndResize(new RectInt32(-32000, -32000, 1200, 800));
            Grid root = new() { Width = 1200, Height = 800 };
            ScreenAnnotationToolbar toolbar = new(CanvasKeyboardShortcuts.GetScreenAnnotationTools(AppPreferences.DefaultToolOrder), new(), null)
                { Visibility = Visibility.Collapsed };
            root.Children.Add(toolbar); window.Content = root;
            // No activation, no visible drawing region, no browser or user documents.
            window.AppWindow.Show(false);
            await LayoutAsync(root, toolbar, 1200);
            toolbar.Visibility = Visibility.Visible;
            List<object> cases = [];
            foreach (ElementTheme theme in new[] { ElementTheme.Light, ElementTheme.Dark })
            foreach (double width in new[] { 1200d, 360d, 1200d })
            {
                root.RequestedTheme = theme;
                root.Width = width;
                await LayoutAsync(root, toolbar, width);
                FrameworkElement header = (FrameworkElement)toolbar.FindName("ToolRow");
                FrameworkElement clear = (FrameworkElement)toolbar.FindName("ClearButton");
                FrameworkElement footer = (FrameworkElement)clear.Parent;
                FrameworkElement save = (FrameworkElement)toolbar.FindName("SaveButton");
                double initialWidth = toolbar.ActualWidth;
                if (header.ActualWidth <= 0 || Math.Abs(footer.ActualWidth - header.ActualWidth) > 1)
                    throw new InvalidOperationException($"Footer width {footer.ActualWidth} does not follow header width {header.ActualWidth}.");
                Rect saveBounds = save.TransformToVisual(footer).TransformBounds(new Rect(0, 0, save.ActualWidth, save.ActualHeight));
                if (saveBounds.Width <= 0 || saveBounds.X < -1 || saveBounds.Right > footer.ActualWidth + 1 || save.ActualHeight <= 0)
                    throw new InvalidOperationException("The Save button is missing or clipped.");
                toolbar.ShowStatus(new string('W', 300));
                await LayoutAsync(root, toolbar, width);
                if (Math.Abs(toolbar.ActualWidth - initialWidth) > 1)
                    throw new InvalidOperationException("Footer text changes the card's intrinsic tool width.");
                TextBlock text = (TextBlock)toolbar.FindName("StatusText");
                FrameworkElement dragHandle = (FrameworkElement)toolbar.FindName("DragHandle");
                foreach (var state in new[] { "normal", "busy", "error", "restored" })
                {
                    if (state == "busy") toolbar.SetBusy(true, "Saving annotation…");
                    else if (state == "error") { toolbar.SetBusy(false); toolbar.ShowStatus("Could not save. Try again.", error: true); }
                    else toolbar.SetBusy(false);
                    await LayoutAsync(root, toolbar, width);
                    if (string.IsNullOrWhiteSpace(text.Text) || text.Visibility != Visibility.Visible || text.ActualWidth < 1 || text.ActualHeight < 1 ||
                        text.Foreground is not Microsoft.UI.Xaml.Media.SolidColorBrush brush || brush.Color.A == 0)
                        throw new InvalidOperationException($"The {state} status is blank or invisible at viewport {width}.");
                }
                cases.Add(new { theme = theme.ToString(), viewport = width, card = toolbar.ActualWidth, header = header.ActualWidth, footer = footer.ActualWidth, save = saveBounds.Width,
                    handle = dragHandle.ActualWidth, text = text.Text, textWidth = text.ActualWidth, textHeight = text.ActualHeight,
                    textVisibility = text.Visibility.ToString() });
            }
            if (GetForegroundWindow() != foreground) throw new InvalidOperationException("The nonactivating layout probe changed focus.");
            List<object> regions = [];
            foreach (double dpi in new[] { 1d, 1.5d, 2d }) regions.Add(await CheckSmallRegionAsync(dpi));
            List<object> selections = [];
            foreach (string kind in new[] { "shape", "shapeWithText", "arrow", "arrowWithText", "freedraw", "text", "mixed", "mixedWithText", "media" })
            {
                root.Width = 1200;
                ScreenAnnotationSelectionPanel selectionPanel = new() { MaxWidth = 1176 };
                selectionPanel.SetSelection(new("annotation", "selection-1", ["shape"], [], kind, new JsonObject(), new(400, 300, 100, 80), false));
                root.Children.Add(selectionPanel);
                await LayoutAsync(root, toolbar, root.Width);
                if (!selectionPanel.PropertyNames.SequenceEqual(AnnotationSelection.Controls(kind)) || selectionPanel.ActualHeight < 48 || selectionPanel.ActualWidth <= 36)
                    throw new InvalidOperationException($"Invalid {kind} properties panel.");
                selections.Add(new { kind, controls = selectionPanel.PropertyNames, width = selectionPanel.ActualWidth, height = selectionPanel.ActualHeight });
                root.Children.Remove(selectionPanel);
            }
            List<object> editors = [];
            foreach (string property in AnnotationSelection.Controls("arrowWithText").Concat(AnnotationSelection.Controls("shapeWithText")).Concat(AnnotationSelection.Controls("freedraw")).Distinct())
            {
                DrawingSettingsPanel editor = new(property);
                editor.SetSettings(new JsonObject { ["currentItemFontSize"] = 28, ["currentItemOpacity"] = 65 });
                root.Children.Add(editor);
                editor.Measure(new Size(400, 500)); editor.Arrange(new Rect(0, 0, editor.DesiredSize.Width, editor.DesiredSize.Height));
                var fields = (StackPanel)editor.Content;
                int expected = property is "strokeColor" or "backgroundColor" ? 2 : 1;
                if (fields.Children.Count != expected || editor.DesiredSize.Height <= 0 || editor.DesiredSize.Height > 200)
                    throw new InvalidOperationException($"The {property} popover contains unrelated or missing properties.");
                editors.Add(new { property, fields = fields.Children.Count, width = editor.DesiredSize.Width, height = editor.DesiredSize.Height });
                root.Children.Remove(editor);
            }
            if (GetForegroundWindow() != foreground) throw new InvalidOperationException("The region layout probe changed focus.");
            report = new { success = true, cases, regions, selections, editors };
        }
        catch (Exception exception) { report = new { success = false, error = exception.ToString() }; }
        // Closing the final XAML window can end the message loop, so commit the report first.
        try { File.WriteAllText(reportPath, JsonSerializer.Serialize(report)); }
        finally { window?.Close(); }
    }

    private static async Task<object> CheckSmallRegionAsync(double dpi)
    {
        AuxiliaryCanvasWindow window = new("Small annotation region check", null,
            CanvasKeyboardShortcuts.GetScreenAnnotationTools(AppPreferences.DefaultToolOrder));
        try
        {
            RectInt32 bounds = new(-32000, -32000, 1200, 800), region = new(100, 80, 100, 20);
            window.EnableScreenAnnotation(bounds, new()
            {
                CaptureRegion = region, Preferences = new(), SaveAsync = _ => Task.FromResult<string?>(null),
                CaptureAsync = _ => throw new InvalidOperationException("The layout test must not capture the desktop."),
                PreferencesChangedAsync = _ => Task.CompletedTask, PlacementChangedAsync = _ => Task.CompletedTask,
            });
            Grid root = (Grid)window.Content;
            root.Width = bounds.Width / dpi; root.Height = bounds.Height / dpi;
            ScreenAnnotationToolbar toolbar = root.Children.OfType<ScreenAnnotationToolbar>().Single();
            toolbar.Visibility = Visibility.Visible;
            await LayoutAsync(root, toolbar, root.Width);
            if (window.AppWindow.Size.Width != bounds.Width || window.AppWindow.Size.Height != bounds.Height)
                throw new InvalidOperationException("The selected region resized its toolbar host.");
            var view = root.Children.OfType<WebView2>().Single();
            var mask = root.Children.OfType<ScreenAnnotationRegionView>().Single();
            var outline = mask.Children.OfType<Microsoft.UI.Xaml.Shapes.Rectangle>().Single(rectangle => rectangle.Stroke is not null);
            ScreenAnnotationViewportArea area = window.AnnotationExportArea!.Value;
            if (view.Clip is not null || mask.Visibility != Visibility.Visible ||
                Math.Abs(view.ActualWidth - root.ActualWidth) > 0.1 || Math.Abs(view.ActualHeight - root.ActualHeight) > 0.1)
                throw new InvalidOperationException($"The capture mask must overlay a full-size drawing surface at {dpi} scale: host={root.ActualWidth}×{root.ActualHeight}, canvas={view.ActualWidth}×{view.ActualHeight}, mask={mask.Visibility}, clip={view.Clip is not null}.");
            if (window.AnnotationCaptureRegion is not { } pixels || pixels.X != region.X || pixels.Y != region.Y ||
                pixels.Width != region.Width || pixels.Height != region.Height ||
                Math.Abs(area.Width - region.Width * view.ActualWidth / bounds.Width) > 0.1 ||
                Math.Abs(area.Height - region.Height * view.ActualHeight / bounds.Height) > 0.1 ||
                Math.Abs(outline.Width - area.Width) > 0.1 || Math.Abs(outline.Height - area.Height) > 0.1 ||
                Math.Abs(Microsoft.UI.Xaml.Controls.Canvas.GetLeft(outline) - area.X) > 0.1 ||
                Math.Abs(Microsoft.UI.Xaml.Controls.Canvas.GetTop(outline) - area.Y) > 0.1)
                throw new InvalidOperationException("The mask and export must use the original pixel selection.");
            foreach (string name in new[] { "SaveButton", "CloseButton" })
            {
                FrameworkElement button = (FrameworkElement)toolbar.FindName(name);
                Rect rectangle = button.TransformToVisual(root).TransformBounds(new Rect(0, 0, button.ActualWidth, button.ActualHeight));
                if (rectangle.Width <= 0 || rectangle.Height <= 0 || rectangle.X < 0 || rectangle.Y < 0 ||
                    rectangle.Right > root.ActualWidth + 0.1 || rectangle.Bottom > root.ActualHeight + 0.1)
                    throw new InvalidOperationException($"{name} is clipped for a {region.Width}x{region.Height} selection at DPI {dpi}.");
            }
            if (IsWindowVisible(window.NativeHandle)) throw new InvalidOperationException("The region check showed a window.");
            return new { dpi, host = new[] { root.ActualWidth, root.ActualHeight }, region = new[] { area.X, area.Y, area.Width, area.Height }, buttonsInsideHost = true };
        }
        finally { window.Close(); }
    }

    private static async Task LayoutAsync(Grid root, ScreenAnnotationToolbar toolbar, double width)
    {
        for (int pass = 0; pass < 3; pass++)
        {
            double height = double.IsNaN(root.Height) ? 800 : root.Height;
            root.Measure(new Size(width, height)); root.Arrange(new Rect(0, 0, width, height)); root.UpdateLayout();
            toolbar.UpdateViewport(); root.UpdateLayout();
            TaskCompletionSource tick = new(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!root.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => tick.TrySetResult()))
                throw new InvalidOperationException("The layout dispatcher stopped.");
            await tick.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [DllImport("user32.dll", ExactSpelling = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll", ExactSpelling = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowVisible(nint window);
    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern nint CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll", ExactSpelling = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteObject(nint value);
    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int SetWindowRgn(nint window, nint region, [MarshalAs(UnmanagedType.Bool)] bool redraw);
}
#endif
