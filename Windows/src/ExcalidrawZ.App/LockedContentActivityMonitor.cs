using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;

namespace ExcalidrawZ.App;

/// <summary>Includes input in WebView child windows; background activity never extends the session.</summary>
internal sealed class LockedContentActivityMonitor : IDisposable
{
    private readonly nint window;
    private readonly SubclassProcedure procedure;
    private readonly DispatcherQueueTimer timer;
    private uint lastInput;
    internal event Action? Activity;
    internal event Action<bool>? SessionChanged;
    internal event Action? Tick;
    internal LockedContentActivityMonitor(nint window, DispatcherQueue dispatcher)
    {
        this.window = window; procedure = HandleMessage;
        if (!SetWindowSubclass(window, procedure, 0x455A4C4B, 0)) throw new Win32Exception(Marshal.GetLastWin32Error());
        if (!WTSRegisterSessionNotification(window, 0))
        { RemoveWindowSubclass(window, procedure, 0x455A4C4B); throw new Win32Exception(Marshal.GetLastWin32Error()); }
        timer = dispatcher.CreateTimer(); timer.Interval = TimeSpan.FromSeconds(1);
        timer.Tick += (_, _) =>
        {
            LastInputInfo info = new() { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
            if (GetLastInputInfo(ref info) && info.Time != lastInput)
            {
                lastInput = info.Time;
                if (GetWindowThreadProcessId(GetForegroundWindow(), out uint process) != 0 && process == Environment.ProcessId) Activity?.Invoke();
            }
            Tick?.Invoke();
        };
        timer.Start();
    }
    private nint HandleMessage(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data)
    {
        if (message == 0x02B1 /* WM_WTSSESSION_CHANGE */)
        {
            if (wParam is 7 or 2 or 4 or 6 /* lock, console/remote disconnect, logoff */) SessionChanged?.Invoke(true);
            else if (wParam is 8 or 1 or 3 /* unlock, console/remote connect */) SessionChanged?.Invoke(false);
        }
        return DefSubclassProc(hwnd, message, wParam, lParam);
    }
    public void Dispose() { timer.Stop(); WTSUnRegisterSessionNotification(window); RemoveWindowSubclass(window, procedure, 0x455A4C4B); }
    [StructLayout(LayoutKind.Sequential)] private struct LastInputInfo { public uint Size, Time; }
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate nint SubclassProcedure(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data);
    [DllImport("comctl32.dll", ExactSpelling = true, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetWindowSubclass(nint hwnd, SubclassProcedure proc, nuint id, nuint data);
    [DllImport("comctl32.dll", ExactSpelling = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool RemoveWindowSubclass(nint hwnd, SubclassProcedure proc, nuint id);
    [DllImport("comctl32.dll", ExactSpelling = true)] private static extern nint DefSubclassProc(nint hwnd, uint message, nuint wParam, nint lParam);
    [DllImport("wtsapi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool WTSRegisterSessionNotification(nint hwnd, uint flags);
    [DllImport("wtsapi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool WTSUnRegisterSessionNotification(nint hwnd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetLastInputInfo(ref LastInputInfo info);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint process);
}
