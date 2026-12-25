using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Controls;

namespace ExcalidrawZ.App.ShellPreview;

internal static class ExplorerPreviewServer
{
    internal const string Argument = "--explorer-preview";
    internal const string ClassIdText = "9a2d5b6e-164e-4310-a33c-8997028e8e57";
    internal const string Name = "ExcalidrawZ Preview";

    internal static void Run()
    {
        Marshal.ThrowExceptionForHR(PreviewInterop.CoInitializeEx(0, 2)); // COINIT_APARTMENTTHREADED
        try
        {
            WinRT.ComWrappersSupport.InitializeComWrappers();
            var controller = DispatcherQueueController.CreateOnCurrentThread();
            var queue = controller.DispatcherQueue;
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(queue));
            var application = new PreviewApplication();
            var factory = new PreviewClassFactory();
            string executable = Environment.ProcessPath ?? throw new IOException("The preview executable path is unavailable.");
            using var stop = new EventWaitHandle(false, EventResetMode.ManualReset, PreviewProcessLifetime.StopEventName(executable));
            using var marker = new EventWaitHandle(false, EventResetMode.ManualReset, PreviewProcessLifetime.MarkerName(executable, Environment.ProcessId));
            Guid id = new(ClassIdText);
            nint factoryPointer = Marshal.GetIUnknownForObject(factory);
            try
            {
                // The COM server is an isolated process, even though it uses the app executable.
                Marshal.ThrowExceptionForHR(PreviewInterop.CoRegisterClassObject(in id, factoryPointer, 4, 1, out uint cookie));
                var idle = queue.CreateTimer();
                idle.Interval = TimeSpan.FromSeconds(20);
                idle.IsRepeating = true;
                idle.Tick += (_, _) => { if (factory.IsIdle()) queue.EnqueueEventLoopExit(); };
                RegisteredWaitHandle stopSignal = ThreadPool.RegisterWaitForSingleObject(stop,
                    (_, _) => queue.TryEnqueue(queue.EnqueueEventLoopExit), null, Timeout.Infinite, executeOnlyOnce: true);
                idle.Start();
                try { queue.RunEventLoop(); }
                finally
                {
                    idle.Stop();
                    stopSignal.Unregister(null!); // No completion event is needed for the dispatcher callback.
                    _ = PreviewInterop.CoRevokeClassObject(cookie);
                    factory.ClosePreviews();
                }
            }
            finally
            {
                Marshal.Release(factoryPointer);
                application.Manager.Dispose();
                controller.ShutdownQueue();
                GC.KeepAlive(application);
            }
        }
        finally { PreviewInterop.CoUninitialize(); }
    }

    private sealed class PreviewApplication : Application
    {
        internal readonly WindowsXamlManager Manager;

        internal PreviewApplication()
        {
            Manager = WindowsXamlManager.InitializeForCurrentThread();
            Resources.MergedDictionaries.Add(new XamlControlsResources());
        }
    }
}

[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
public sealed class PreviewClassFactory : IPreviewClassFactory
{
    private readonly List<WeakReference<ExplorerPreviewHandler>> instances = [];
    private DateTimeOffset lastActivation = DateTimeOffset.UtcNow;
    private int serverLocks;

    public int CreateInstance(nint outer, in Guid interfaceId, out nint result)
    {
        result = 0;
        if (outer != 0) return unchecked((int)0x80040110); // CLASS_E_NOAGGREGATION
        try
        {
            var handler = new ExplorerPreviewHandler();
            int hr = PreviewInterop.QueryInterface(handler, in interfaceId, out result);
            if (hr >= 0)
            {
                lastActivation = DateTimeOffset.UtcNow;
                instances.RemoveAll(reference => !reference.TryGetTarget(out _));
                instances.Add(new(handler));
            }
            return hr;
        }
        catch (Exception error) { return Marshal.GetHRForException(error); }
    }

    public int LockServer(bool locked)
    {
        if (locked) serverLocks++;
        else if (serverLocks > 0) serverLocks--;
        return PreviewInterop.Ok;
    }

    internal bool IsIdle()
    {
        if (serverLocks > 0 || DateTimeOffset.UtcNow - lastActivation < TimeSpan.FromSeconds(35)) return false;
        if (instances.Any(reference => reference.TryGetTarget(out var handler) && handler.HasWindow)) return false;
        // COM owns a strong reference while the Shell can reuse an instance after Unload.
        GC.Collect();
        instances.RemoveAll(reference => !reference.TryGetTarget(out _));
        return instances.Count == 0;
    }

    internal void ClosePreviews()
    {
        foreach (var reference in instances)
            if (reference.TryGetTarget(out var preview)) preview.Dispose();
    }
}
