using ExcalidrawZ.App;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using System.Text.Json.Nodes;
using ExcalidrawZ.Domain.Documents;
using Windows.ApplicationModel.DataTransfer;
using ExcalidrawZ.Canvas.Clipboard;
using System.Runtime.InteropServices;

using InMemoryRandomAccessStream source = new();
BitmapEncoder fixture = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, source);
byte[] pixels = new byte[3840 * 2160 * 4];
for (int offset = 0; offset < pixels.Length; offset += 4)
{ pixels[offset] = 103; pixels[offset + 1] = 69; pixels[offset + 2] = 35; pixels[offset + 3] = 255; }
fixture.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, 3840, 2160, 96, 96, pixels);
await fixture.FlushAsync(); source.Seek(0);
byte[] original = new byte[checked((int)source.Size)];
using (var reader = source.AsStreamForRead()) await reader.ReadExactlyAsync(original);
foreach (var (quality, width) in new[] { ("original", 3840u), ("balanced", 2880u), ("compact", 1920u) })
{
    foreach (string format in new[] { "png", "jpeg" })
    {
        var image = await ScreenAnnotationImageEncoder.EncodeAsync(original, format, quality, 1920, 1080, CancellationToken.None);
        byte[] bytes = image.Bytes;
        if (image.Width != width || image.Height != width * 9 / 16)
            throw new InvalidDataException("The quality preset changed aspect ratio or has the wrong dimensions.");
        string expected = format == "jpeg" ? "image/jpeg" : "image/png";
        if (image.MimeType != expected)
            throw new InvalidDataException("The encoded image MIME type is incorrect.");
        using InMemoryRandomAccessStream encoded = new();
        using (DataWriter writer = new(encoded.GetOutputStreamAt(0))) { writer.WriteBytes(bytes); await writer.StoreAsync(); writer.DetachStream(); }
        encoded.Seek(0); BitmapDecoder decoder = await BitmapDecoder.CreateAsync(encoded);
        if (decoder.PixelWidth != width) throw new InvalidDataException("The actual encoded image dimensions are incorrect.");
        var sample = (await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore,
            new BitmapTransform { Bounds = new BitmapBounds { Width = 1, Height = 1 } }, ExifOrientationMode.IgnoreExifOrientation,
            ColorManagementMode.ColorManageToSRgb)).DetachPixelData();
        if (Math.Abs(sample[0] - 103) > 4 || Math.Abs(sample[1] - 69) > 4 || Math.Abs(sample[2] - 35) > 4)
            throw new InvalidDataException("The native encoder changed screenshot colors or channel order.");
        if (format == "png" && quality == "original" && !bytes.AsSpan().SequenceEqual(original))
            throw new InvalidDataException("Original PNG was unnecessarily recompressed.");
    }
}
Console.WriteLine("Annotation encoding: PNG/JPEG and Original/Balanced/Compact dimensions, aspect ratio and MIME verified.");
if (args.Length == 1 && File.Exists(args[0]))
{
    JsonObject snapshot = JsonNode.Parse(await File.ReadAllTextAsync(args[0]))!.AsObject();
    JsonObject document = ScreenAnnotationDocumentFactory.Create(snapshot, original, 3840, 2160, 1920, 1080);
    _ = ExcalidrawDocument.Parse(document.ToJsonString());
    var image = await ScreenAnnotationImageEncoder.EncodeAsync(original, "png", "balanced", 1920, 1080, CancellationToken.None);
    using InMemoryRandomAccessStream stream = new();
    using (DataWriter writer = new(stream.GetOutputStreamAt(0)))
    { writer.WriteBytes(image.Bytes); await writer.StoreAsync(); writer.DetachStream(); }
    stream.Seek(0);
    DataPackage package = new();
    package.SetBitmap(RandomAccessStreamReference.CreateFromStream(stream));
    using var copied = await (await package.GetView().GetBitmapAsync()).OpenReadAsync();
    BitmapDecoder copiedImage = await BitmapDecoder.CreateAsync(copied);
    if (copiedImage.PixelWidth != image.Width || copiedImage.PixelHeight != image.Height)
        throw new InvalidDataException("The PNG Clipboard package lost its image.");
    Console.WriteLine("Actual bundled-canvas snapshot, native image composition/encoding and in-memory Clipboard image package verified; system Clipboard untouched.");
}
foreach (bool alwaysBusy in new[] { false, true })
{
    int flushes = 0; DataPackage? accepted = null;
    using CancellationTokenSource annotation = new();
    using RetainedClipboardPublisher publisher = new(new ClipboardWriteRetry((_, _) => Task.CompletedTask),
        package => accepted = package,
        () => { if (++flushes < 3 || alwaysBusy) Marshal.ThrowExceptionForHR(ClipboardWriteRetry.CannotOpenClipboard); },
        () => 42);
    await publisher.PublishAsync(original, "image/png", bitmap: true, annotation.Token);
    // Closing the annotation cancels its token. The main window's publisher must retain
    // the bitmap and finish (or safely defer) Flush independently of that window.
    annotation.Cancel();
    await publisher.Persistence;
    if (flushes != (alwaysBusy ? 6 : 3)) throw new InvalidDataException("Clipboard contention was not retried correctly.");
    using var reference = await (await accepted!.GetView().GetBitmapAsync()).OpenReadAsync();
    BitmapDecoder retained = await BitmapDecoder.CreateAsync(reference);
    if (retained.PixelWidth != 3840 || retained.PixelHeight != 2160)
        throw new InvalidDataException("Closing annotation or a busy Flush lost the copied bitmap.");
}
Console.WriteLine("Recorded Flush HRESULT reproduced: retry recovery and permanent-busy image retention survive annotation cancellation; system Clipboard untouched.");

// App exit must wait for the pending Flush before disposing the source, including when
// an earlier background retry exhausted its budget. No real clipboard calls are made.
foreach (bool backgroundExhausted in new[] { false, true })
{
    bool busy = backgroundExhausted; int calls = 0; byte[]? persisted = null;
    DataPackage? package = null;
    using RetainedClipboardPublisher publisher = new(new ClipboardWriteRetry((_, _) => Task.CompletedTask),
        value => package = value, () => { calls++; if (busy) Marshal.ThrowExceptionForHR(ClipboardWriteRetry.CannotOpenClipboard); persisted = original.ToArray(); }, () => 42);
    await publisher.PublishAsync(original, "image/png", bitmap: true, CancellationToken.None);
    if (!publisher.HasPendingPersistence) throw new InvalidDataException("An unpublished Flush was omitted from exit work.");
    if (backgroundExhausted)
    {
        await publisher.Persistence;
        if (await publisher.FlushForExitAsync()) throw new InvalidDataException("Exit was allowed while Clipboard remained busy.");
        if (calls != 12 || !publisher.HasPendingPersistence) throw new InvalidDataException("Busy exit released or lost its retained source.");
        using var stillAvailable = await (await package!.GetView().GetBitmapAsync()).OpenReadAsync();
        if (stillAvailable.Size == 0) throw new InvalidDataException("A failed exit discarded the copied image.");
        busy = false;
    }
    if (!await publisher.FlushForExitAsync() || publisher.HasPendingPersistence) throw new InvalidDataException("Exit did not complete Clipboard persistence.");
    publisher.Dispose();
    if (persisted is null || !persisted.AsSpan().SequenceEqual(original)) throw new InvalidDataException("The persisted copy did not survive source disposal.");
}

{
    nint owner = 42; int flushes = 0;
    using RetainedClipboardPublisher publisher = new(new ClipboardWriteRetry((_, _) => Task.CompletedTask),
        _ => { }, () => flushes++, () => owner);
    await publisher.PublishAsync(original, "image/png", bitmap: true, CancellationToken.None);
    owner = 99;
    if (!await publisher.FlushForExitAsync() || flushes != 0) throw new InvalidDataException("Exit touched a newer clipboard owner.");
}

{
    TaskCompletionSource retryStarted = new(TaskCreationOptions.RunContinuationsAsynchronously), resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
    int publications = 0;
    using RetainedClipboardPublisher publisher = new(new ClipboardWriteRetry((_, token) => { retryStarted.TrySetResult(); return resume.Task.WaitAsync(token); }),
        _ => { if (++publications == 1) Marshal.ThrowExceptionForHR(ClipboardWriteRetry.CannotOpenClipboard); }, () => { }, () => 42);
    Task publishing = publisher.PublishAsync(original, "image/png", bitmap: true, CancellationToken.None);
    await retryStarted.Task;
    Task<bool> exiting = publisher.FlushForExitAsync();
    if (exiting.IsCompleted) throw new InvalidDataException("Exit ignored an in-flight Clipboard publication.");
    resume.SetResult();
    await publishing;
    if (!await exiting) throw new InvalidDataException("Exit failed to await publication and persistence.");
}
Console.WriteLine("App-exit Clipboard persistence verified: immediate exit, exhausted background retry, busy exit retention, newer owner and in-flight publication.");
