#if DEBUG
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace ExcalidrawZ.App.Diagnostics;

// Observe only whether our offscreen diagnostic window ever takes focus. Other
// foreground changes can come from the developer continuing to use the desktop.
internal sealed class NativeParityForegroundGuard : IDisposable
{
    private readonly WinEventCallback callback;
    private readonly nint hook;
    internal bool TookFocus { get; private set; }

    internal NativeParityForegroundGuard(nint diagnosticWindow)
    {
        callback = (_, _, window, _, _, _, _) => { if (window == diagnosticWindow) TookFocus = true; };
        hook = SetWinEventHook(3, 3, 0, callback, 0, 0, 0);
        if (hook == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    public void Dispose() { _ = UnhookWinEvent(hook); GC.KeepAlive(callback); }

    private delegate void WinEventCallback(nint hook, uint eventType, nint window, int objectId, int childId, uint threadId, uint time);
    [DllImport("user32.dll", SetLastError = true)] private static extern nint SetWinEventHook(uint eventMin, uint eventMax, nint module, WinEventCallback callback, uint processId, uint threadId, uint flags);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool UnhookWinEvent(nint hook);
}
#endif
