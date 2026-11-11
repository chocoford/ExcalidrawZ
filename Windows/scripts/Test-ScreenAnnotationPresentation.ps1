# Exercises the production Win32 presentation gate on an invisible, unactivated HWND.
# Does not capture or modify the desktop, show the app, or change keyboard focus.
$ErrorActionPreference = 'Stop'
$source = [IO.File]::ReadAllText((Join-Path $PSScriptRoot '../src/ExcalidrawZ.App/ScreenAnnotationPresentation.cs'))
Add-Type -TypeDefinition ("using System;`n" + $source + @'

public static class AnnotationPresentationProbe
{
    public static void Run()
    {
        nint before = GetForegroundWindow();
        nint window = CreateWindowExW(0, "STATIC", "Annotation test", 0x80000000, 0, 0, 1280, 720, 0, 0, 0, 0);
        if (window == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        nint region = CreateRectRgn(0, 0, 0, 0);
        try
        {
            var presentation = new ScreenAnnotationPresentation(window);
            if (GetWindowRgn(window, region) != 2) throw new Exception("The startup region was not applied.");
            _ = GetRgnBox(region, out Rect box);
            if (box.Left != 0 || box.Top != 0 || box.Right != 1 || box.Bottom != 1)
                throw new Exception("The unprepared full-screen surface was exposed.");
            presentation.Reveal();
            if (GetWindowRgn(window, region) != 0) throw new Exception("The prepared canvas remains clipped.");
            _ = GetWindowRect(window, out Rect bounds);
            if (bounds.Right - bounds.Left != 1280 || bounds.Bottom - bounds.Top != 720)
                throw new Exception("Preparation changed the canvas viewport size.");
            if (IsWindowVisible(window) || GetForegroundWindow() != before)
                throw new Exception("The test unexpectedly showed a window or changed focus.");
        }
        finally { DeleteObject(region); DestroyWindow(window); }
    }
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern nint CreateWindowExW(uint exStyle, string className, string name, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool DestroyWindow(nint window);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern int GetWindowRgn(nint window, nint region);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern bool GetWindowRect(nint window, out Rect bounds);
    [DllImport("gdi32.dll", ExactSpelling = true)] private static extern nint CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll", ExactSpelling = true)] private static extern bool DeleteObject(nint region);
    [DllImport("gdi32.dll", ExactSpelling = true)] private static extern int GetRgnBox(nint region, out Rect bounds);
}
'@)
[ExcalidrawZ.App.AnnotationPresentationProbe]::Run()
Write-Output 'Annotation presentation: startup clipped, reveal restores full viewport, no visible window or focus changes.'
