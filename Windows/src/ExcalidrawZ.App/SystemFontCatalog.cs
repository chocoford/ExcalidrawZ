using System.ComponentModel;
using System.Runtime.InteropServices;

namespace ExcalidrawZ.App;

internal static class SystemFontCatalog
{
    // Empty lfFaceName + DEFAULT_CHARSET enumerates named system font families.
    // https://learn.microsoft.com/windows/win32/api/wingdi/nf-wingdi-enumfontfamiliesexw
    internal static string[] Families()
    {
        nint context = CreateCompatibleDC(0);
        if (context == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
            LogFont query = new() { CharSet = 1, FaceName = "" };
            FontCallback callback = (font, _, _, _) =>
            {
                string name = Marshal.PtrToStructure<LogFont>(font).FaceName;
                if (!string.IsNullOrWhiteSpace(name) && !name.StartsWith('@')) names.Add(name);
                return 1;
            };
            _ = EnumFontFamiliesEx(context, ref query, callback, 0, 0); GC.KeepAlive(callback);
            if (names.Count == 0) throw new IOException(AppText.Get("WindowsCouldNotEnumerateInstalled_a86bd28"));
            return names.Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
        }
        finally { _ = DeleteDC(context); }
    }
    [StructLayout(LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private struct LogFont
    {
        public int Height, Width, Escapement, Orientation, Weight;
        public byte Italic, Underline, StrikeOut, CharSet, OutPrecision, ClipPrecision, Quality, PitchAndFamily;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string FaceName;
    }
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int FontCallback(nint font, nint metrics, uint type, nint state);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern nint CreateCompatibleDC(nint device);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteDC(nint device);
    [DllImport("gdi32.dll", EntryPoint = "EnumFontFamiliesExW", CharSet = CharSet.Unicode)] private static extern int EnumFontFamiliesEx(nint context, ref LogFont query, FontCallback callback, nint state, uint flags);
}
