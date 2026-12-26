using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using ExcalidrawZ.Domain.Documents;

namespace ExcalidrawZ.App.ShellPreview;

internal enum ExplorerPreviewState { Drawing, Empty, Locked, TooLarge, Unavailable }

internal sealed record ExplorerPreviewContent(ExplorerPreviewState State, ExcalidrawDocument? Document = null)
{
    internal const int MaximumBytes = 32 * 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int ReadStream(nint instance, [Out] byte[] buffer, uint count, out uint bytesRead);

    internal static ExplorerPreviewContent ReadMarshaled(nint marshalStream, CancellationToken token)
    {
        // Thread-pool threads are MTA; obtain a proxy for the Explorer-owned stream in this apartment.
        int initialized = PreviewInterop.CoInitializeEx(0, 0);
        try
        {
            int result = PreviewInterop.CoGetInterfaceAndReleaseStream(marshalStream, in PreviewInterop.StreamInterface, out nint stream);
            Marshal.ThrowExceptionForHR(result);
            try
            {
                var read = Marshal.GetDelegateForFunctionPointer<ReadStream>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(stream), 3 * IntPtr.Size));
                using MemoryStream content = new();
                byte[] chunk = new byte[64 * 1024];
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    uint length = (uint)Math.Min(chunk.Length, MaximumBytes + 1 - content.Length);
                    result = read(stream, chunk, length, out uint bytesRead);
                    Marshal.ThrowExceptionForHR(result);
                    if (bytesRead > length) return new(ExplorerPreviewState.Unavailable);
                    content.Write(chunk, 0, (int)bytesRead);
                    if (content.Length > MaximumBytes) return new(ExplorerPreviewState.TooLarge);
                    if (result == PreviewInterop.False || bytesRead == 0) break;
                }
                return Parse(content.GetBuffer().AsSpan(0, (int)content.Length), token);
            }
            finally { Marshal.Release(stream); }
        }
        finally { if (initialized >= 0) PreviewInterop.CoUninitialize(); }
    }

    internal static ExplorerPreviewContent Parse(ReadOnlySpan<byte> content, CancellationToken token = default)
    {
        if (content.Length > MaximumBytes) return new(ExplorerPreviewState.TooLarge);
        if (content.StartsWith(new byte[] { 0xef, 0xbb, 0xbf })) content = content[3..];
        if (LockedContentEnvelope.IsLocked(content)) return new(ExplorerPreviewState.Locked);

        try
        {
            token.ThrowIfCancellationRequested();
            var document = ExcalidrawDocument.Parse(Utf8.GetString(content));
            var root = document.Root;
            if (root.TryGetProperty("type", out var type) && !type.ValueEquals("excalidraw") ||
                !root.TryGetProperty("elements", out var elements))
                return new(ExplorerPreviewState.Unavailable);
            if (elements.GetArrayLength() > 8_000) return new(ExplorerPreviewState.TooLarge);
            int pointCount = 0;
            bool hasDrawing = false;
            foreach (JsonElement element in elements.EnumerateArray())
            {
                token.ThrowIfCancellationRequested();
                if (element.ValueKind != JsonValueKind.Object ||
                    element.TryGetProperty("isDeleted", out var deleted) && deleted.ValueKind == JsonValueKind.True) continue;
                if (element.TryGetProperty("points", out var points) && points.ValueKind == JsonValueKind.Array)
                {
                    pointCount += points.GetArrayLength();
                    if (pointCount > 100_000) return new(ExplorerPreviewState.TooLarge);
                }
                hasDrawing |= element.TryGetProperty("type", out var kind) && kind.ValueKind == JsonValueKind.String &&
                    kind.GetString() is ("rectangle" or "diamond" or "ellipse" or "line" or "arrow" or "freedraw" or
                        "text" or "image" or "pdf" or "frame" or "magicframe");
            }
            return new(hasDrawing ? ExplorerPreviewState.Drawing : ExplorerPreviewState.Empty, document);
        }
        catch (Exception error) when (error is ArgumentException or JsonException)
        { return new(ExplorerPreviewState.Unavailable); }
    }
}
