using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace ExcalidrawZ.App;

internal sealed record DesktopCapture(byte[] Png, uint Width, uint Height, RectInt32 Bounds);

internal static class ScreenCaptureService
{
    public static async Task<DesktopCapture> CaptureExcludingAsync(RectInt32 bounds, nint window, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!GetWindowDisplayAffinity(window, out uint previous) || !SetWindowDisplayAffinity(window, 0x11 /* WDA_EXCLUDEFROMCAPTURE */))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not exclude the annotation overlay from the screen capture.");
        try
        {
            // Keep the overlay visible. DWM excludes this window (including its marks and toolbar)
            // from the captured desktop, so freezing never hides or reloads the drawing surface.
            await WaitForDesktopAsync();
            token.ThrowIfCancellationRequested();
            return await CaptureAsync(bounds);
        }
        finally { SetWindowDisplayAffinity(window, previous); }
    }

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetWindowDisplayAffinity(nint window, uint affinity);
    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowDisplayAffinity(nint window, out uint affinity);
    internal static Task WaitForDesktopAsync() => Task.Run(() => Marshal.ThrowExceptionForHR(DwmFlush()));
    public static RectInt32 ForegroundScreen()
    {
        nint foreground = GetForegroundWindow();
        return DisplayArea.GetFromWindowId(Microsoft.UI.Win32Interop.GetWindowIdFromWindow(foreground), DisplayAreaFallback.Primary).OuterBounds;
    }

    public static async Task<DesktopCapture> CaptureAsync(RectInt32 bounds)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0 || (long)bounds.Width * bounds.Height > 64_000_000)
            throw new InvalidOperationException("The selected screen is too large to capture.");
        nint screen = GetDC(0), memory = 0, bitmap = 0, previous = 0;
        byte[] pixels = new byte[checked(bounds.Width * bounds.Height * 4)];
        try
        {
            if (screen == 0 || (memory = CreateCompatibleDC(screen)) == 0 || (bitmap = CreateCompatibleBitmap(screen, bounds.Width, bounds.Height)) == 0)
                throw new Win32Exception(Marshal.GetLastWin32Error());
            previous = SelectObject(memory, bitmap);
            if (!BitBlt(memory, 0, 0, bounds.Width, bounds.Height, screen, bounds.X, bounds.Y, 0x40CC0020))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            SelectObject(memory, previous); previous = 0;
            BitmapInfo info = new() { Header = new() { Size = 40, Width = bounds.Width, Height = -bounds.Height, Planes = 1, BitCount = 32 } };
            if (GetDIBits(screen, bitmap, 0, (uint)bounds.Height, pixels, ref info, 0) != bounds.Height)
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        finally
        {
            if (previous != 0 && memory != 0) SelectObject(memory, previous);
            if (bitmap != 0) DeleteObject(bitmap); if (memory != 0) DeleteDC(memory); if (screen != 0) _ = ReleaseDC(0, screen);
        }
        using InMemoryRandomAccessStream output = new();
        BitmapEncoder encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)bounds.Width, (uint)bounds.Height, 96, 96, pixels);
        await encoder.FlushAsync(); return new(await BytesAsync(output), (uint)bounds.Width, (uint)bounds.Height, bounds);
    }

    public static async Task<DesktopCapture> CropAsync(DesktopCapture capture, RectInt32 bounds)
    {
        using InMemoryRandomAccessStream input = new();
        using (DataWriter writer = new(input.GetOutputStreamAt(0))) { writer.WriteBytes(capture.Png); await writer.StoreAsync(); }
        input.Seek(0); BitmapDecoder decoder = await BitmapDecoder.CreateAsync(input);
        uint x = (uint)Math.Clamp(bounds.X, 0, (int)capture.Width - 1), y = (uint)Math.Clamp(bounds.Y, 0, (int)capture.Height - 1);
        uint width = (uint)Math.Clamp(bounds.Width, 1, (int)(capture.Width - x)), height = (uint)Math.Clamp(bounds.Height, 1, (int)(capture.Height - y));
        var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore,
            new BitmapTransform { Bounds = new BitmapBounds { X = x, Y = y, Width = width, Height = height } }, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
        using InMemoryRandomAccessStream output = new(); BitmapEncoder encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, width, height, 96, 96, data.DetachPixelData()); await encoder.FlushAsync();
        return new(await BytesAsync(output), width, height, new RectInt32(capture.Bounds.X + (int)x, capture.Bounds.Y + (int)y, (int)width, (int)height));
    }
    private static async Task<byte[]> BytesAsync(InMemoryRandomAccessStream stream)
    { stream.Seek(0); byte[] bytes = new byte[checked((int)stream.Size)]; using var input = stream.AsStreamForRead(); await input.ReadExactlyAsync(bytes); return bytes; }

    [StructLayout(LayoutKind.Sequential)] private struct BitmapHeader
    { public uint Size; public int Width, Height; public ushort Planes, BitCount; public uint Compression, SizeImage; public int XPelsPerMeter, YPelsPerMeter; public uint ClrUsed, ClrImportant; }
    [StructLayout(LayoutKind.Sequential)] private struct BitmapInfo { public BitmapHeader Header; public uint Colors; }
    [DllImport("user32.dll", ExactSpelling = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern nint GetForegroundWindow();
    [DllImport("dwmapi.dll", ExactSpelling = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int DwmFlush();
    [DllImport("user32.dll", ExactSpelling = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern nint GetDC(nint window);
    [DllImport("user32.dll", ExactSpelling = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int ReleaseDC(nint window, nint dc);
    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern nint CreateCompatibleBitmap(nint dc, int width, int height);
    [DllImport("gdi32.dll", ExactSpelling = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern nint SelectObject(nint dc, nint item);
    [DllImport("gdi32.dll", ExactSpelling = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteObject(nint item);
    [DllImport("gdi32.dll", ExactSpelling = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool BitBlt(nint destination, int x, int y, int width, int height, nint source, int sourceX, int sourceY, uint operation);
    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int GetDIBits(nint dc, nint bitmap, uint start, uint lines, [Out] byte[] pixels, ref BitmapInfo info, uint usage);
}
