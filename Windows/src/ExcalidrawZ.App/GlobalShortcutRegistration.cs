using System.ComponentModel;
using System.Runtime.InteropServices;

namespace ExcalidrawZ.App;

internal sealed class GlobalShortcutRegistration : IDisposable
{
    private const int ShortcutId = 0x455A;
    private readonly nint window;
    private readonly SubclassProcedure procedure;
    private readonly Action invoke;
    private bool disposed;

    public GlobalShortcutRegistration(nint window, uint modifiers, uint key, Action invoke)
    {
        this.window = window; this.invoke = invoke; procedure = Handle;
        if (!SetWindowSubclass(window, procedure, ShortcutId, 0)) throw new Win32Exception(Marshal.GetLastWin32Error());
        if (!RegisterHotKey(window, ShortcutId, modifiers | 0x4000, key))
        { RemoveWindowSubclass(window, procedure, ShortcutId); throw new InvalidOperationException("This shortcut is already in use. Choose another screen annotation shortcut."); }
    }
    private nint Handle(nint handle, uint message, nuint wParam, nint lParam, nuint id, nuint data)
    {
        if (!disposed && message == 0x0312 && wParam == ShortcutId) { invoke(); return 0; }
        return DefSubclassProc(handle, message, wParam, lParam);
    }
    public void Dispose()
    {
        if (disposed) return; disposed = true; UnregisterHotKey(window, ShortcutId); RemoveWindowSubclass(window, procedure, ShortcutId);
    }
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate nint SubclassProcedure(nint handle, uint message, nuint wParam, nint lParam, nuint id, nuint data);
    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);
    [DllImport("user32.dll", ExactSpelling = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool UnregisterHotKey(nint window, int id);
    [DllImport("comctl32.dll", ExactSpelling = true, SetLastError = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetWindowSubclass(nint window, SubclassProcedure procedure, nuint id, nuint data);
    [DllImport("comctl32.dll", ExactSpelling = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool RemoveWindowSubclass(nint window, SubclassProcedure procedure, nuint id);
    [DllImport("comctl32.dll", ExactSpelling = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern nint DefSubclassProc(nint window, uint message, nuint wParam, nint lParam);
}
