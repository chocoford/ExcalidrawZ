using System.ComponentModel;
using System.Runtime.InteropServices;

namespace ExcalidrawZ.App;

/// <summary>Prepares the full-size XAML/WebView surface without exposing its first blank frames.</summary>
internal sealed class ScreenAnnotationPresentation : IDisposable
{
    private readonly nint window;
    private readonly SubclassProcedure procedure;
    private int renderX, renderY;

    public void SetRenderPoint(int x, int y) { renderX = x; renderY = y; }

    public ScreenAnnotationPresentation(nint window, int renderX = 0, int renderY = 0)
    {
        this.window = window;
        this.renderX = renderX; this.renderY = renderY;
        procedure = HandleMessage;
        Conceal();
        if (!SetWindowSubclass(window, procedure, 0x455A414E, 0)) throw new Win32Exception(Marshal.GetLastWin32Error());
        try { ConfigureTransparency(); }
        catch { RemoveWindowSubclass(window, procedure, 0x455A414E); throw; }
        int disabled = 1;
        _ = DwmSetWindowAttribute(window, 3 /* DWMWA_TRANSITIONS_FORCEDISABLED */, ref disabled, sizeof(int));
    }

    private void ConfigureTransparency()
    {
        Margins margins = default;
        Marshal.ThrowExceptionForHR(DwmExtendFrameIntoClientArea(window, ref margins));
        nint region = CreateRectRgn(-2, -2, -1, -1);
        if (region == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            // Enable per-pixel composition, with an empty blur region. Neither the desktop nor
            // the opaque toolbar is blurred, and no layered-window global alpha is involved.
            BlurBehind blur = new() { Flags = 3, Enable = 1, Region = region };
            Marshal.ThrowExceptionForHR(DwmEnableBlurBehindWindow(window, ref blur));
        }
        finally { DeleteObject(region); }
    }

    private nint HandleMessage(nint handle, uint message, nuint wParam, nint lParam, nuint id, nuint data)
    {
        if (message == 0x0014 /* WM_ERASEBKGND */ && GetClientRect(handle, out var bounds))
        {
            // Black GDI pixels carry zero alpha beneath the composition surface.
            if (FillRect((nint)wParam, ref bounds, GetStockObject(4 /* BLACK_BRUSH */)) != 0) return 1;
        }
        if (message == 0x031E /* WM_DWMCOMPOSITIONCHANGED */)
        {
            try { ConfigureTransparency(); }
            catch (Exception error) { System.Diagnostics.Debug.WriteLine("Annotation composition: " + error.Message); }
        }
        return DefSubclassProc(handle, message, wParam, lParam);
    }

    public void Dispose() => RemoveWindowSubclass(window, procedure, 0x455A414E);

    [StructLayout(LayoutKind.Sequential)] private struct Margins { public int Left, Right, Top, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct BlurBehind { public uint Flags; public int Enable; public nint Region; public int Transition; }
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate nint SubclassProcedure(nint handle, uint message, nuint wParam, nint lParam, nuint id, nuint data);
    [DllImport("comctl32.dll", ExactSpelling = true, SetLastError = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetWindowSubclass(nint window, SubclassProcedure procedure, nuint id, nuint data);
    [DllImport("comctl32.dll", ExactSpelling = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool RemoveWindowSubclass(nint window, SubclassProcedure procedure, nuint id);
    [DllImport("comctl32.dll", ExactSpelling = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern nint DefSubclassProc(nint window, uint message, nuint wParam, nint lParam);
    [DllImport("dwmapi.dll", ExactSpelling = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int DwmExtendFrameIntoClientArea(nint window, ref Margins margins);
    [DllImport("dwmapi.dll", ExactSpelling = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int DwmEnableBlurBehindWindow(nint window, ref BlurBehind blur);
    [DllImport("user32.dll", ExactSpelling = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetClientRect(nint window, out NativeRect rect);
    [DllImport("user32.dll", ExactSpelling = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int FillRect(nint dc, ref NativeRect rect, nint brush);
    [DllImport("gdi32.dll", ExactSpelling = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern nint GetStockObject(int index);

    public void Conceal()
    {
        // A nonempty region keeps the active renderer painting while concealing the full-screen surface.
        // Unlike a layered-window alpha change, this does not change WinUI/WebView composition.
        nint region = CreateRectRgn(renderX, renderY, renderX + 1, renderY + 1);
        if (region == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        if (SetWindowRgn(window, region, false) == 0)
        {
            int error = Marshal.GetLastWin32Error();
            DeleteObject(region);
            throw new Win32Exception(error);
        }
        // Successful SetWindowRgn transfers ownership of the region to Windows.
    }

    public void Reveal()
    {
        if (SetWindowRgn(window, 0, true) == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint CreateRectRgn(int left, int top, int right, int bottom);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(nint value);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int SetWindowRgn(nint window, nint region, [MarshalAs(UnmanagedType.Bool)] bool redraw);

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int DwmSetWindowAttribute(nint window, uint attribute, ref int value, int size);
}
