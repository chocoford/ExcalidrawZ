using System.Buffers.Binary;
using System.Text.Json;
using ExcalidrawZ.Canvas.Bridge;
using ExcalidrawZ.Storage.Documents;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private sealed record NativePngPlan(JsonElement Document, string Theme, bool Background, bool Editable, int Scale, bool AllowLargeScene = false);
    private sealed record NativePngSize(int Width, int Height, bool IsLarge, bool CanExport);

    private async Task<NativePngSize?> MeasureNativePngAsync(string context, NativePngPlan plan, CancellationToken token)
    {
        var measurement = await RequestDrawingExportAsync(context, NativePngRequest(context, "png-measure", plan), token);
        if (!measurement.GetProperty("supported").GetBoolean()) return null;
        return new(measurement.GetProperty("width").GetInt32(), measurement.GetProperty("height").GetInt32(),
            measurement.GetProperty("isLarge").GetBoolean(), measurement.GetProperty("canExport").GetBoolean());
    }

    private static object NativePngRequest(string context, string format, NativePngPlan plan, string? id = null) => new
    {
        contextId = context, format, document = plan.Document, theme = plan.Theme,
        withBackground = plan.Background, embedScene = plan.Editable, scale = plan.Scale, exportID = id, allowLargeScene = plan.AllowLargeScene,
    };

    private async Task WriteNativePngAsync(string destination, string context, NativePngPlan plan,
        Action<double, bool> report, CancellationToken token)
    {
        const int chunkLimit = 256 * 1024;
        string id = Guid.NewGuid().ToString("D");
        var client = canvasHost?.Client ?? throw new IOException(AppText.Get("TheDrawingHasChangedOpen_afd073c"));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromMinutes(10));
        try
        {
            await AtomicFileDocumentStore.WriteGeneratedAsync(destination, EncodeAndTransferAsync, deadline.Token);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && deadline.IsCancellationRequested)
        {
            throw new TimeoutException(AppText.Get("NativePngExportTimedOut"));
        }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try
            {
                await client.RequestAsync(BridgeMessage.Create(BridgeEvents.RequestExport,
                    new { contextId = context, format = "png-release", exportID = id }), BridgeEvents.DocumentExport,
                    TimeSpan.FromSeconds(3), cleanup.Token);
            }
            catch (Exception error) { System.Diagnostics.Debug.WriteLine($"Release PNG export: {error.Message}"); }
        }

        async Task EncodeAndTransferAsync(Stream output, CancellationToken cancellation)
        {
            report(0, false);
            var started = await RequestDrawingExportAsync(context, NativePngRequest(context, "png-begin", plan, id), cancellation);
            VerifyExportId(started);
            JsonElement status;
            while (true)
            {
                status = await RequestDrawingExportAsync(context, new { contextId = context, format = "png-status", exportID = id }, cancellation);
                VerifyExportId(status);
                string? phase = status.GetProperty("status").GetString();
                if (phase == "finished") break;
                if (phase != "encoding")
                    throw new IOException(status.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String
                        ? message.GetString() : AppText.Get("NativePngExportIncomplete"));
                report(status.GetProperty("progress").GetDouble(), false);
                await Task.Delay(TimeSpan.FromMilliseconds(150), cancellation);
            }
            long total = status.GetProperty("totalBytes").GetInt64();
            int limit = Math.Min(chunkLimit, status.GetProperty("maxChunkBytes").GetInt32());
            int width = status.GetProperty("width").GetInt32(), height = status.GetProperty("height").GetInt32();
            if (total < 33 || limit <= 0 || width <= 0 || height <= 0 ||
                status.GetProperty("mimeType").GetString() != "image/png") throw InvalidPng();

            report(0, true);
            for (long offset = 0; offset < total;)
            {
                int length = (int)Math.Min(limit, total - offset);
                var chunk = await RequestDrawingExportAsync(context,
                    new { contextId = context, format = "png-chunk", exportID = id, offset, length }, cancellation);
                VerifyExportId(chunk);
                string? base64 = chunk.GetProperty("base64").GetString();
                if (chunk.GetProperty("offset").GetInt64() != offset || chunk.GetProperty("length").GetInt32() != length ||
                    base64 is null || base64.Length != 4 * ((length + 2) / 3)) throw InvalidPng();
                byte[] bytes = Convert.FromBase64String(base64);
                if (bytes.Length != length) throw InvalidPng();
                if (offset == 0 && (bytes.Length < 24 || !bytes.AsSpan(..8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
                    !bytes.AsSpan(12, 4).SequenceEqual("IHDR"u8) || BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16, 4)) != width ||
                    BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(20, 4)) != height)) throw InvalidPng();
                await output.WriteAsync(bytes, cancellation);
                offset += length;
                report((double)offset / total, true);
            }
        }

        void VerifyExportId(JsonElement result)
        {
            if (result.GetProperty("exportID").GetString() != id) throw InvalidPng();
        }

        static IOException InvalidPng() => new(AppText.Get("NativePngExportIncomplete"));
    }
}
