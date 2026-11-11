using System.Runtime.InteropServices;
using ExcalidrawZ.Canvas.Clipboard;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Streams;

namespace ExcalidrawZ.App;

/// <summary>Keeps published clipboard data alive after its originating annotation window closes.</summary>
internal sealed class RetainedClipboardPublisher : IDisposable
{
    private readonly ClipboardWriteRetry retry;
    private readonly Action<DataPackage> publish;
    private readonly Action persist;
    private readonly Func<nint> clipboardOwner;
    private readonly CancellationTokenSource lifetime = new();
    private DataPackage? content;
    private InMemoryRandomAccessStream? image;
    private nint publishedOwner;
    private bool contentPersisted;
    private int publications;
    private TaskCompletionSource publicationsIdle = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool disposed;
    internal Task Persistence { get; private set; } = Task.CompletedTask;
    internal bool HasPendingPersistence => !disposed && (publications > 0 ||
        (content is not null && !contentPersisted && clipboardOwner() == publishedOwner));

    internal RetainedClipboardPublisher(ClipboardWriteRetry? retry = null, Action<DataPackage>? publish = null,
        Action? persist = null, Func<nint>? clipboardOwner = null)
    {
        this.retry = retry ?? new(); this.publish = publish ?? Clipboard.SetContent;
        this.persist = persist ?? Clipboard.Flush; this.clipboardOwner = clipboardOwner ?? GetClipboardOwner;
    }

    internal async Task PublishAsync(byte[] bytes, string mime, bool bitmap, CancellationToken token,
        Action<string, Exception?>? trace = null)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        DataPackage package = new() { RequestedOperation = DataPackageOperation.Copy };
        InMemoryRandomAccessStream? stream = null;
        if (publications++ == 0) publicationsIdle = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            if (bitmap)
            {
                stream = new();
                using (DataWriter writer = new(stream.GetOutputStreamAt(0)))
                { writer.WriteBytes(bytes); await writer.StoreAsync().AsTask(token); writer.DetachStream(); }
                stream.Seek(0); package.SetBitmap(RandomAccessStreamReference.CreateFromStream(stream));
            }
            else
            {
                string json = System.Text.Encoding.UTF8.GetString(bytes);
                package.SetText(json); package.SetData(mime, json);
            }
            await retry.PublishAsync(() => publish(package), token);
            ObjectDisposedException.ThrowIf(disposed, this);
            // Do not dispose the previous source until Windows has accepted the new package.
            image?.Dispose(); image = stream; stream = null; content = package;
            publishedOwner = clipboardOwner(); contentPersisted = false;
            Persistence = PersistAsync(package, publishedOwner, trace, lifetime.Token);
        }
        finally
        {
            stream?.Dispose();
            if (--publications == 0) publicationsIdle.TrySetResult();
        }
    }

    private bool IsCurrent(DataPackage package, nint owner) =>
        !disposed && ReferenceEquals(content, package) && clipboardOwner() == owner;

    internal async Task<bool> FlushForExitAsync(CancellationToken token = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        // Keep the UI dispatcher and data providers alive until publication and any running
        // background Flush have finished. A failed background attempt gets a fresh retry here.
        while (publications > 0) await publicationsIdle.Task.WaitAsync(token);
        await Persistence.WaitAsync(token);
        if (!HasPendingPersistence) return true;
        DataPackage package = content!;
        nint owner = publishedOwner;
        bool saved = await retry.TryPersistAsync(persist, () => IsCurrent(package, owner), token);
        if (saved && ReferenceEquals(content, package)) contentPersisted = true;
        // A newer clipboard owner no longer depends on our source. Do not republish old data.
        return !HasPendingPersistence;
    }

    private async Task PersistAsync(DataPackage package, nint owner, Action<string, Exception?>? trace, CancellationToken token)
    {
        try
        {
            // Clipboard listeners (including remote clipboard sync) may open the clipboard
            // immediately after publication. Persistence runs after that notification unwinds,
            // independently of the originating window's cancellation token.
            await Task.Delay(80, token);
            // Delayed rendering may change the global sequence number without replacing the
            // source. The actual owner and package identity determine whether this is still ours.
            bool saved = await retry.TryPersistAsync(persist, () => IsCurrent(package, owner), token);
            if (saved && ReferenceEquals(content, package)) contentPersisted = true;
            trace?.Invoke(saved ? "Clipboard persisted" : "Clipboard source retained; persistence busy or superseded", null);
        }
        catch (OperationCanceledException) when (disposed) { }
        catch (Exception exception) { trace?.Invoke("Clipboard source retained after persistence error", exception); }
    }

    public void Dispose()
    {
        if (disposed) return; disposed = true;
        lifetime.Cancel(); lifetime.Dispose(); content = null; image?.Dispose(); image = null;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint GetClipboardOwner();
}
