#if DEBUG
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace ExcalidrawZ.App.Diagnostics;

internal static class ScreenAnnotationFreezeCheck
{
    internal static async Task RunAsync()
    {
        string reportPath = Path.Combine(AppContext.BaseDirectory, "annotation-freeze-check.json");
        nint foreground = GetForegroundWindow();
        AuxiliaryCanvasWindow? window = null;
        Window? lifetime = null;
        object report;
        try
        {
            // Never activate or show this window. These are the production background and toolbar
            // transitions, with synthetic pixels; no user desktop, documents or browser are opened.
            lifetime = new(); // Keep the dispatcher alive while testing closure of the annotation window.
            window = new("Annotation state check", null);
            int captures = 0;
            bool fail = false;
            bool waitForCapture = false;
            TaskCompletionSource<DesktopCapture> pendingCapture = new(TaskCreationOptions.RunContinuationsAsynchronously);
            RectInt32 bounds = new(-32000, -32000, 800, 600);
            byte[] png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVQIHWP4z8DwHwAFgAI/ScLbtAAAAABJRU5ErkJggg==");
            window.EnableScreenAnnotation(bounds, new()
            {
                Preferences = new(), SaveAsync = _ => Task.FromResult<string?>(null),
                CaptureAsync = token =>
                {
                    token.ThrowIfCancellationRequested(); captures++;
                    if (fail) throw new InvalidOperationException("Synthetic capture failure");
                    if (waitForCapture) return pendingCapture.Task.WaitAsync(token);
                    return Task.FromResult(new DesktopCapture(png, 1, 1, bounds));
                },
                PreferencesChangedAsync = _ => Task.CompletedTask,
                PlacementChangedAsync = _ => Task.CompletedTask,
            });
            var root = (Microsoft.UI.Xaml.Controls.Grid)window.Content;
            var toolbar = root.Children.OfType<Views.ScreenAnnotationToolbar>().Single();
            ToggleButton button = (ToggleButton)toolbar.FindName("FreezeButton");
            if (window.IsAnnotationFrozen || button.IsChecked == true || captures != 0)
                throw new InvalidOperationException("Annotation does not start live.");
            await window.ToggleAnnotationFreezeAsync();
            if (!window.IsAnnotationFrozen || button.IsChecked != true || captures != 1)
                throw new InvalidOperationException("Freeze did not commit a captured background.");
            var frozen = await window.CaptureAnnotationBackgroundAsync(CancellationToken.None);
            if (captures != 1 || !ReferenceEquals(frozen.Png, png)) throw new InvalidOperationException("A frozen save recaptured the desktop.");
            await window.ToggleAnnotationFreezeAsync();
            if (window.IsAnnotationFrozen || button.IsChecked == true || captures != 1)
                throw new InvalidOperationException("Resume should clear the background without another capture.");
            await window.CaptureAnnotationBackgroundAsync(CancellationToken.None);
            if (captures != 2) throw new InvalidOperationException("A live save must capture the current desktop.");
            fail = true;
            try { await window.ToggleAnnotationFreezeAsync(); throw new InvalidOperationException("Capture unexpectedly succeeded."); }
            catch (InvalidOperationException error) when (error.Message == "Synthetic capture failure") { }
            if (window.IsAnnotationFrozen || button.IsChecked == true)
                throw new InvalidOperationException("A failed capture left the UI frozen.");
            fail = false;
            await window.ToggleAnnotationFreezeAsync();
            if (!window.IsAnnotationFrozen || captures != 4) throw new InvalidOperationException("A failed freeze cannot be retried.");
            await window.ToggleAnnotationFreezeAsync();
            using CancellationTokenSource canceled = new(); canceled.Cancel();
            try { await window.CaptureAnnotationBackgroundAsync(canceled.Token); throw new InvalidOperationException("A canceled save captured the desktop."); }
            catch (OperationCanceledException) { }
            if (IsWindowVisible(window.NativeHandle) || GetForegroundWindow() != foreground)
                throw new InvalidOperationException("The invisible check showed a window or changed focus.");
            waitForCapture = true;
            CancellationToken closing = window.AnnotationCancellation;
            Task pending = window.ToggleAnnotationFreezeAsync();
            window.Close();
            try { await pending; throw new InvalidOperationException("Closing did not cancel the pending freeze."); }
            catch (OperationCanceledException) when (closing.IsCancellationRequested) { }
            foreach (string outcome in new[] { "cancel", "failure", "success" }) await CheckSaveAsync(outcome);
            await CheckRegionCropAsync();
            if (GetForegroundWindow() != foreground) throw new InvalidOperationException("Closing the hidden annotation changed focus.");
            report = new { success = true, captures, liveDefault = true, frozenSaveReusedBackground = true, failedFreezeRetried = true, pendingCloseCanceled = true,
                successfulSaveCloses = true, canceledOrFailedSaveRemainsOpen = true, selectedPixelsOnly = true };
        }
        catch (Exception exception) { report = new { success = false, error = exception.ToString() }; }
        try { File.WriteAllText(reportPath, JsonSerializer.Serialize(report)); }
        finally { if (window is { IsClosed: false }) window.Close(); lifetime?.Close(); }
    }

    private static async Task CheckRegionCropAsync()
    {
        byte[] pixels = new byte[120 * 80 * 4];
        for (int y = 0; y < 80; y++)
        for (int x = 0; x < 120; x++)
        {
            int offset = (y * 120 + x) * 4;
            bool inside = x is >= 35 and < 45 && y is >= 17 and < 22;
            pixels[offset] = inside ? (byte)68 : (byte)255;
            pixels[offset + 1] = inside ? (byte)204 : (byte)0;
            pixels[offset + 2] = 0; pixels[offset + 3] = 255;
        }
        using InMemoryRandomAccessStream source = new();
        BitmapEncoder encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, source);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, 120, 80, 96, 96, pixels);
        await encoder.FlushAsync();
        source.Seek(0); byte[] png = new byte[checked((int)source.Size)];
        using (var input = source.AsStreamForRead()) await input.ReadExactlyAsync(png);
        var cropped = await ScreenCaptureService.CropAsync(new(png, 120, 80, new RectInt32(-1920, -100, 120, 80)), new RectInt32(35, 17, 10, 5));
        if (cropped.Width != 10 || cropped.Height != 5 || cropped.Bounds.X != -1885 || cropped.Bounds.Y != -83)
            throw new InvalidOperationException("Region cropping changed its pixel bounds or monitor offset.");
        using InMemoryRandomAccessStream result = new();
        using (DataWriter writer = new(result.GetOutputStreamAt(0))) { writer.WriteBytes(cropped.Png); await writer.StoreAsync(); writer.DetachStream(); }
        result.Seek(0); BitmapDecoder decoder = await BitmapDecoder.CreateAsync(result);
        byte[] data = (await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore,
            new BitmapTransform(), ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage)).DetachPixelData();
        for (int offset = 0; offset < data.Length; offset += 4)
            if (data[offset] != 68 || data[offset + 1] != 204 || data[offset + 2] != 0)
                throw new InvalidOperationException("Pixels outside the selected region leaked into the cropped background.");
    }

    private static async Task CheckSaveAsync(string outcome)
    {
        AuxiliaryCanvasWindow window = new("Annotation save check", null);
        try
        {
            TaskCompletionSource<string?> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource enteredSave = new(TaskCreationOptions.RunContinuationsAsynchronously);
            window.EnableScreenAnnotation(new RectInt32(-32000, -32000, 800, 600), new()
            {
                Preferences = new(), SaveAsync = _ => { enteredSave.TrySetResult(); return completion.Task; },
                CaptureAsync = _ => throw new InvalidOperationException("Unexpected screen capture during save completion check."),
                PreferencesChangedAsync = _ => Task.CompletedTask, PlacementChangedAsync = _ => Task.CompletedTask,
            });
            nint handle = window.NativeHandle;
            // Simulate the ready surface without ever showing or activating its native window.
            if (SetWindowRgn(handle, 0, false) == 0) throw new InvalidOperationException("Could not prepare the hidden save check.");
            Task saving = window.SaveAndCloseAnnotationAsync(new());
            await enteredSave.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if (window.IsClosed || saving.IsCompleted) throw new InvalidOperationException("Save closed before its destination finished writing.");
            if (!IsConcealed(handle)) throw new InvalidOperationException("Save did not conceal the annotation before capturing.");
            // CaptureExcludingAsync restores this flag before encoding/writing has completed.
            // That restoration must not expose the full annotation surface again.
            if (!SetWindowDisplayAffinity(handle, 0x11) || !SetWindowDisplayAffinity(handle, 0) || !IsConcealed(handle))
                throw new InvalidOperationException("Restoring capture affinity exposed the pending save.");
            if (outcome == "failure") completion.SetException(new IOException("Synthetic save failure"));
            else completion.SetResult(outcome == "success" ? "Saved" : null);
            try { await saving; }
            catch (IOException error) when (outcome == "failure" && error.InnerException is IOException { Message: "Synthetic save failure" }) { }
            if (window.IsClosed != (outcome == "success")) throw new InvalidOperationException("Incorrect annotation close behavior after " + outcome);
            if (!window.IsClosed && IsConcealed(handle)) throw new InvalidOperationException("Canceled or failed save did not restore the annotation.");
        }
        finally { if (!window.IsClosed) window.Close(); }
    }

    private static bool IsConcealed(nint handle)
    {
        nint region = CreateRectRgn(0, 0, 0, 0);
        if (region == 0) throw new InvalidOperationException("Could not inspect the annotation region.");
        try
        {
            if (GetWindowRgn(handle, region) == 0) return false;
            _ = GetRgnBox(region, out var bounds);
            return bounds.Right - bounds.Left == 1 && bounds.Bottom - bounds.Top == 1;
        }
        finally { DeleteObject(region); }
    }

    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll", ExactSpelling = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int GetWindowRgn(nint window, nint region);
    [DllImport("user32.dll", ExactSpelling = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int SetWindowRgn(nint window, nint region, [MarshalAs(UnmanagedType.Bool)] bool redraw);
    [DllImport("user32.dll", ExactSpelling = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetWindowDisplayAffinity(nint window, uint affinity);
    [DllImport("gdi32.dll", ExactSpelling = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern nint CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll", ExactSpelling = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int GetRgnBox(nint region, out NativeRect bounds);
    [DllImport("gdi32.dll", ExactSpelling = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteObject(nint value);
    [DllImport("user32.dll", ExactSpelling = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll", ExactSpelling = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowVisible(nint window);
}
#endif
