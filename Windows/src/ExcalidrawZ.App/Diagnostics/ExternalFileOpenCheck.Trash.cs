#if DEBUG
using System.Text.Json;
using ExcalidrawZ.App.ViewModels;
using ExcalidrawZ.Canvas.Bridge;
using ExcalidrawZ.Canvas.Hosting;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Storage.Documents;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace ExcalidrawZ.App.Diagnostics;

internal static partial class ExternalFileOpenCheck
{
    private static async Task CheckDeletedCardCoverAsync(WebViewCanvasHost host, ExcalidrawDocument drawing, string directory)
    {
        string testRoot = Path.Combine(directory, "deleted-card-check"), root = Path.Combine(testRoot, "documents");
        LibraryCatalog catalog = new(root, Path.Combine(testRoot, "catalog.sqlite3")); catalog.Initialize();
        string path = Path.Combine(root, "Deleted drawing.excalidraw");
        await File.WriteAllTextAsync(path, drawing.ToJson()); catalog.RegisterFile(path);
        var deleted = catalog.MoveToTrash(path);
        string retained = catalog.TrashContentPath(deleted.Id);
        if (File.Exists(path)) throw new InvalidOperationException("The deleted card test did not remove the original file.");
        using JsonDocument scene = JsonDocument.Parse(await File.ReadAllBytesAsync(retained));
        var preview = await host.Client.RequestAsync(BridgeMessage.Create(BridgeEvents.RequestPreview,
            new { document = scene.RootElement, theme = "light", fitToElements = true }), BridgeEvents.DocumentPreview, TimeSpan.FromSeconds(20));
        byte[] bytes = Convert.FromBase64String(preview.GetProperty("blobData").GetString()!);
        using InMemoryRandomAccessStream stream = new();
        using (DataWriter writer = new(stream.GetOutputStreamAt(0))) { writer.WriteBytes(bytes); await writer.StoreAsync(); writer.DetachStream(); }
        stream.Seek(0); var decoder = await BitmapDecoder.CreateAsync(stream);
        byte[] pixels = (await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, new BitmapTransform(), ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage)).DetachPixelData();
        if (pixels.Length < 8 || !Enumerable.Range(1, pixels.Length / 4 - 1).Any(index => !pixels.AsSpan(index * 4, 4).SequenceEqual(pixels.AsSpan(0, 4))))
            throw new InvalidOperationException("The retained drawing produced a blank deleted-item cover.");
        stream.Seek(0); BitmapImage image = new() { DecodePixelWidth = 320 }; await image.SetSourceAsync(stream);
        var document = SidebarDocumentItem.FromPath(retained, modifiedAt: File.GetLastWriteTimeUtc(retained), displayName: deleted.Name);
        if (!document.TrySetCover(image, "light", document.CoverRevision) || !ReferenceEquals(document.CoverImage, image))
            throw new InvalidOperationException("The shared file-card model did not retain the deleted drawing's rendered cover.");
        string restored = catalog.RestoreFromTrash(deleted.Id);
        if (!File.Exists(restored)) throw new InvalidOperationException("The preview test could not recover its drawing.");
    }
}
#endif
