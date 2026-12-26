using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Xaml.Hosting;
using Windows.Graphics;

namespace ExcalidrawZ.App.ShellPreview;

[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
public sealed class ExplorerPreviewHandler : IPreviewStreamInitializer, IShellPreviewHandler, IPreviewSite, IPreviewOleWindow, IPreviewVisuals, IDisposable
{
    private readonly SynchronizationContext? ownerContext = SynchronizationContext.Current;
    private nint stream, parent, window;
    private PreviewRect bounds;
    private DesktopWindowXamlSource? island;
    private ExplorerPreviewPane? pane;
    private CancellationTokenSource? previewLifetime;
    private object? site;
    private uint? background, foreground;

    ~ExplorerPreviewHandler()
    {
        // Explorer normally calls Unload. Release an abandoned stream from its original COM apartment.
        nint pendingStream = stream;
        if (pendingStream != 0)
            ownerContext?.Post(static pointer => Marshal.Release((nint)pointer!), pendingStream);
    }

    internal bool HasWindow => window != 0 && PreviewInterop.IsWindow(window);

    public int Initialize(nint inputStream, uint mode)
    {
        if (inputStream == 0) return PreviewInterop.InvalidArgument;
        if (stream != 0 || previewLifetime is not null) return unchecked((int)0x800704DF); // ERROR_ALREADY_INITIALIZED
        Marshal.AddRef(inputStream);
        stream = inputStream;
        return PreviewInterop.Ok;
    }

    public int SetWindow(nint parentWindow, in PreviewRect rectangle)
    {
        if (parentWindow == 0 || !PreviewInterop.IsWindow(parentWindow)) return PreviewInterop.InvalidArgument;
        if (HasWindow && parent != parentWindow && PreviewInterop.SetParent(window, parentWindow) == 0)
            return PreviewInterop.Fail;
        parent = parentWindow;
        return SetRect(in rectangle);
    }

    public int SetRect(in PreviewRect rectangle)
    {
        bounds = rectangle;
        if (!HasWindow) return PreviewInterop.Ok;
        try
        {
            int width = (int)Math.Clamp((long)bounds.Right - bounds.Left, 1, int.MaxValue);
            int height = (int)Math.Clamp((long)bounds.Bottom - bounds.Top, 1, int.MaxValue);
            if (!PreviewInterop.SetWindowPos(window, 0, bounds.Left, bounds.Top, width, height, 0x14))
                return PreviewInterop.Fail;
            island?.SiteBridge.MoveAndResize(new RectInt32(0, 0, width, height));
            return PreviewInterop.Ok;
        }
        catch (Exception error) { return Marshal.GetHRForException(error); }
    }

    public int DoPreview()
    {
        if (stream == 0 || parent == 0 || previewLifetime is not null) return PreviewInterop.Fail;
        try
        {
            // The island gets a host HWND owned by this process, rather than attaching to Explorer directly.
            window = PreviewInterop.CreateWindowEx(0, "Static", null, 0x56000000, 0, 0, 1, 1, parent, 0, 0, 0);
            if (window == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            island = new DesktopWindowXamlSource();
            island.Initialize(Win32Interop.GetWindowIdFromWindow(window));
            pane = new ExplorerPreviewPane(background, foreground);
            island.Content = pane;
            Marshal.ThrowExceptionForHR(SetRect(in bounds));
            island.SiteBridge.Show();

            int result = PreviewInterop.CoMarshalInterThreadInterfaceInStream(in PreviewInterop.StreamInterface, stream, out nint marshaled);
            Marshal.ThrowExceptionForHR(result);
            ReleaseStream();
            CancellationTokenSource lifetime = new();
            previewLifetime = lifetime;
            _ = RenderAsync(pane, marshaled, lifetime);
            return PreviewInterop.Ok;
        }
        catch (Exception error)
        {
            _ = Unload();
            return Marshal.GetHRForException(error);
        }
    }

    private static async Task RenderAsync(ExplorerPreviewPane view, nint marshaled, CancellationTokenSource lifetime)
    {
        var token = lifetime.Token;
        try
        {
            // Always start the worker so it releases the marshaled stream, even if selection already changed.
            var result = await Task.Run(() => ExplorerPreviewContent.ReadMarshaled(marshaled, token));
            if (!token.IsCancellationRequested) await view.ShowAsync(result, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            System.Diagnostics.Debug.WriteLine($"Explorer drawing preview: {error.Message}");
            if (!token.IsCancellationRequested) view.ShowUnavailable();
        }
        finally { lifetime.Dispose(); }
    }

    public void Dispose()
    {
        _ = Unload();
        GC.SuppressFinalize(this);
    }

    public int Unload()
    {
        // A completed renderer disposes its own token after dropping its scene/stream references.
        var lifetime = previewLifetime;
        previewLifetime = null;
        try { lifetime?.Cancel(); }
        catch (ObjectDisposedException) { }
        ReleaseStream();
        pane = null;
        try { island?.Dispose(); }
        catch (COMException) { }
        finally
        {
            island = null;
            if (HasWindow) _ = PreviewInterop.DestroyWindow(window);
            window = 0;
        }
        return PreviewInterop.Ok;
    }

    private void ReleaseStream()
    {
        if (stream == 0) return;
        Marshal.Release(stream);
        stream = 0;
    }

    public int SetFocus()
    {
        if (!HasWindow) return PreviewInterop.False;
        _ = PreviewInterop.SetFocus(window);
        return PreviewInterop.Ok;
    }

    public int QueryFocus(out nint focused)
    {
        focused = PreviewInterop.GetFocus();
        if (focused != 0 && HasWindow && (focused == window || PreviewInterop.IsChild(window, focused)))
            return PreviewInterop.Ok;
        focused = 0;
        return PreviewInterop.Ok;
    }

    public int TranslateAccelerator(nint message)
    {
        try { return site is IPreviewFrame frame ? frame.TranslateAccelerator(message) : PreviewInterop.False; }
        catch (COMException error) { return error.HResult; }
    }

    public int SetSite(object? previewSite) { site = previewSite; return PreviewInterop.Ok; }
    public int GetSite(in Guid interfaceId, out nint result)
    {
        result = 0;
        try { return site is { } value ? PreviewInterop.QueryInterface(value, in interfaceId, out result) : PreviewInterop.Fail; }
        catch (Exception error) { return Marshal.GetHRForException(error); }
    }
    public int GetWindow(out nint preview) { preview = HasWindow ? window : 0; return preview != 0 ? PreviewInterop.Ok : PreviewInterop.Fail; }
    public int ContextSensitiveHelp(bool enterMode) => PreviewInterop.NotImplemented;

    public int SetBackgroundColor(uint color) { background = color; pane?.SetShellColors(background, foreground); return PreviewInterop.Ok; }
    public int SetTextColor(uint color) { foreground = color; pane?.SetShellColors(background, foreground); return PreviewInterop.Ok; }
    public int SetFont(nint logFont) => PreviewInterop.NotImplemented;
}
