using System.Runtime.InteropServices;

namespace ExcalidrawZ.App.ShellPreview;

[StructLayout(LayoutKind.Sequential)]
public struct PreviewRect
{
    public int Left, Top, Right, Bottom;
}

[ComVisible(true), Guid("B824B49D-22AC-4161-AC8A-9916E8FA3F7F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IPreviewStreamInitializer
{
    [PreserveSig] int Initialize(nint inputStream, uint mode);
}

[ComVisible(true), Guid("8895B1C6-B41F-4C1C-A562-0D564250836F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IShellPreviewHandler
{
    [PreserveSig] int SetWindow(nint parentWindow, in PreviewRect rectangle);
    [PreserveSig] int SetRect(in PreviewRect rectangle);
    [PreserveSig] int DoPreview();
    [PreserveSig] int Unload();
    [PreserveSig] int SetFocus();
    [PreserveSig] int QueryFocus(out nint focused);
    [PreserveSig] int TranslateAccelerator(nint message);
}

[ComVisible(true), Guid("FC4801A3-2BA9-11CF-A229-00AA003D7352"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IPreviewSite
{
    [PreserveSig] int SetSite([MarshalAs(UnmanagedType.IUnknown)] object? previewSite);
    [PreserveSig] int GetSite(in Guid interfaceId, out nint result);
}

[ComVisible(true), Guid("00000114-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IPreviewOleWindow
{
    [PreserveSig] int GetWindow(out nint preview);
    [PreserveSig] int ContextSensitiveHelp([MarshalAs(UnmanagedType.Bool)] bool enterMode);
}

[ComVisible(true), Guid("196BF9A5-B346-4EF0-AA1E-5DCDB76768B1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IPreviewVisuals
{
    [PreserveSig] int SetBackgroundColor(uint color);
    [PreserveSig] int SetFont(nint logFont);
    [PreserveSig] int SetTextColor(uint color);
}

[ComImport, Guid("FEC9F41B-D67F-4860-BAF9-1061AECE13BB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPreviewFrame
{
    [PreserveSig] int GetWindowContext(nint frameInfo);
    [PreserveSig] int TranslateAccelerator(nint message);
}

[ComVisible(true), Guid("00000001-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IPreviewClassFactory
{
    [PreserveSig] int CreateInstance(nint outer, in Guid interfaceId, out nint result);
    [PreserveSig] int LockServer([MarshalAs(UnmanagedType.Bool)] bool locked);
}

internal static class PreviewInterop
{
    internal const int Ok = 0, False = 1, Fail = unchecked((int)0x80004005),
        NotImplemented = unchecked((int)0x80004001), InvalidArgument = unchecked((int)0x80070057);
    internal static readonly Guid StreamInterface = new("0000000C-0000-0000-C000-000000000046");

    internal static int QueryInterface(object instance, in Guid interfaceId, out nint result)
    {
        nint unknown = Marshal.GetIUnknownForObject(instance);
        try { return Marshal.QueryInterface(unknown, in interfaceId, out result); }
        finally { Marshal.Release(unknown); }
    }

    [DllImport("ole32.dll", ExactSpelling = true)]
    internal static extern int CoInitializeEx(nint reserved, uint apartment);

    [DllImport("ole32.dll", ExactSpelling = true)]
    internal static extern void CoUninitialize();

    [DllImport("ole32.dll", ExactSpelling = true)]
    internal static extern int CoRegisterClassObject(in Guid classId, nint factory, uint context, uint flags, out uint cookie);

    [DllImport("ole32.dll", ExactSpelling = true)]
    internal static extern int CoRevokeClassObject(uint cookie);

    [DllImport("ole32.dll", ExactSpelling = true)]
    internal static extern int CoMarshalInterThreadInterfaceInStream(in Guid interfaceId, nint instance, out nint marshalStream);

    [DllImport("ole32.dll", ExactSpelling = true)]
    internal static extern int CoGetInterfaceAndReleaseStream(nint marshalStream, in Guid interfaceId, out nint instance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern nint CreateWindowEx(int extendedStyle, string className, string? name, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern nint SetParent(nint window, nint parent);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern bool DestroyWindow(nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern bool IsWindow(nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern bool IsChild(nint parent, nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern nint GetFocus();

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern nint SetFocus(nint window);
}
