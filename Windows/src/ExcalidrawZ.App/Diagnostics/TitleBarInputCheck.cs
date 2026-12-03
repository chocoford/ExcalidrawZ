#if DEBUG
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Graphics;

namespace ExcalidrawZ.App.Diagnostics;

/// <summary>Checks the production caption registration on a hidden, nonactivating native window.</summary>
internal static class TitleBarInputCheck
{
    internal static async Task RunAsync()
    {
        Window? window = null;
        object report;
        nint foreground = GetForegroundWindow();
        try
        {
            window = new Window { Content = new Grid(), ExtendsContentIntoTitleBar = true };
            nint handle = WinRT.Interop.WindowNative.GetWindowHandle(window);
            nint region = CreateRectRgn(0, 0, 0, 0);
            if (region == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            if (SetWindowRgn(handle, region, false) == 0)
            {
                int error = Marshal.GetLastWin32Error(); DeleteObject(region); throw new Win32Exception(error);
            }
            window.AppWindow.IsShownInSwitchers = false;
            window.AppWindow.MoveAndResize(new RectInt32(-32000, -32000, 1280, 800));
            window.AppWindow.Show(false);
            InputNonClientPointerSource input = InputNonClientPointerSource.GetForWindowId(window.AppWindow.Id);
            List<object> cases = [];
            foreach (double scale in new[] { 1d, 1.25d, 1.5d, 2d })
            foreach (int width in new[] { 700, 1280 })
            foreach (string page in new[] { "Home", "Canvas", "HomeAgain" })
            {
                window.AppWindow.Resize(new SizeInt32((int)(width * scale), (int)(800 * scale)));
                TaskCompletionSource layout = new(TaskCreationOptions.RunContinuationsAsynchronously);
                window.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => layout.TrySetResult());
                await layout.Task.WaitAsync(TimeSpan.FromSeconds(3));
                RectInt32 Px(int x, int y, int w, int h) => new((int)(x * scale), (int)(y * scale), (int)(w * scale), (int)(h * scale));
                RectInt32 title = Px(8, 0, width - 160, 44);
                List<RectInt32> controls = [Px(8, 6, 36, 32), Px(72, 5, 260, 34)];
                if (page == "Canvas") { controls.Add(Px(360, 5, 34, 34)); controls.Add(Px(402, 5, 34, 34)); }
                TitleBarInputRegions.Apply(input, title, controls);
                TaskCompletionSource tick = new(TaskCreationOptions.RunContinuationsAsynchronously);
                window.DispatcherQueue.TryEnqueue(() => tick.TrySetResult());
                await tick.Task.WaitAsync(TimeSpan.FromSeconds(3));
                var captions = input.GetRegionRects(NonClientRegionKind.Caption);
                var passthrough = input.GetRegionRects(NonClientRegionKind.Passthrough);
                bool Contains(RectInt32 rect, int x, int y) => x >= rect.X && x < rect.X + rect.Width && y >= rect.Y && y < rect.Y + rect.Height;
                bool Drags(int x, int y) => captions.Any(rect => Contains(rect, (int)(x * scale), (int)(y * scale))) &&
                    !passthrough.Any(rect => Contains(rect, (int)(x * scale), (int)(y * scale)));
                if (!Drags(398, 20) || !Drags(width - 180, 20) || !Drags(370, 2))
                    throw new InvalidOperationException($"Blank caption space is not draggable in {page} at {scale} scale.");
                if (Drags(100, 20) || Drags(370, 20) == (page == "Canvas"))
                    throw new InvalidOperationException($"The {page} control hit regions are stale or overlap the caption.");
                cases.Add(new { scale, width, page, captionCount = captions.Length, controlCount = passthrough.Length });
            }
            if (GetForegroundWindow() != foreground) throw new InvalidOperationException("The invisible title bar check changed focus.");
            report = new { success = true, cases };
        }
        catch (Exception error) { report = new { success = false, error = error.ToString() }; }
        try { File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "titlebar-input-check.json"), JsonSerializer.Serialize(report)); }
        finally { window?.Close(); }
    }

    [DllImport("user32.dll", ExactSpelling = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern nint GetForegroundWindow();
    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern nint CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll", ExactSpelling = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteObject(nint value);
    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int SetWindowRgn(nint window, nint region, [MarshalAs(UnmanagedType.Bool)] bool redraw);
}
#endif
