using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using System.Runtime.InteropServices;

namespace ExcalidrawZ.App;

/// <summary>Only the annotation window has a clear backdrop; its toolbar remains opaque.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable",
    Justification = "SystemBackdrop owns this lifecycle; OnTargetDisconnected releases its brush and compositor when Window.SystemBackdrop is cleared.")]
internal sealed partial class ScreenAnnotationBackdrop : SystemBackdrop
{
    private Windows.UI.Composition.Compositor? compositor;
    [ThreadStatic] private static nint dispatcherController;

    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop target, XamlRoot xamlRoot)
    {
        // The OS compositor requires the OS dispatcher queue in addition to WinUI's queue.
        // Retain its controller for the UI thread's lifetime so later annotation windows can reuse it.
        if (Windows.System.DispatcherQueue.GetForCurrentThread() is null && dispatcherController == 0)
            Marshal.ThrowExceptionForHR(CreateDispatcherQueueController(new() { Size = Marshal.SizeOf<QueueOptions>(), ThreadType = 2, ApartmentType = 2 }, out dispatcherController));
        compositor = new();
        target.SystemBackdrop = compositor.CreateColorBrush(Microsoft.UI.Colors.Transparent);
        base.OnTargetConnected(target, xamlRoot);
    }

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop target)
    {
        var brush = target.SystemBackdrop;
        target.SystemBackdrop = null;
        brush?.Dispose();
        compositor?.Dispose();
        compositor = null;
        base.OnTargetDisconnected(target);
    }

    [StructLayout(LayoutKind.Sequential)] private struct QueueOptions { public int Size, ThreadType, ApartmentType; }
    [DllImport("CoreMessaging.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int CreateDispatcherQueueController(QueueOptions options, out nint controller);
}
