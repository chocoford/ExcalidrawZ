using System.Text.Json.Nodes;
using Windows.Storage.Pickers;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private bool isPickingCanvasImages;
    private static readonly Dictionary<string, string> CanvasImageTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = "image/png", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".jfif"] = "image/jfif",
        [".svg"] = "image/svg+xml", [".gif"] = "image/gif", [".webp"] = "image/webp", [".bmp"] = "image/bmp",
        [".ico"] = "image/x-icon", [".avif"] = "image/avif",
    };

    private async Task PickCanvasImagesAsync()
    {
        if (isDisposed || isPickingCanvasImages || isInsertDialogOpen || exportDialog is not null ||
            currentPage != MainPage.Canvas || pendingDocumentLoad is not null || !ViewModel.IsCanvasReady ||
            CurrentInsertContext is not { } contextId) return;
        isPickingCanvasImages = true;
        try
        {
            // A native toolbar click does not grant WebView JavaScript the transient user activation
            // required by showOpenFilePicker. Own the picker here and send only confirmed files.
            FileOpenPicker picker = new() { SuggestedStartLocation = PickerLocationId.PicturesLibrary, ViewMode = PickerViewMode.Thumbnail };
            foreach (string extension in CanvasImageTypes.Keys) picker.FileTypeFilter.Add(extension);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            var files = await picker.PickMultipleFilesAsync();
            if (files.Count == 0 || isDisposed || CurrentInsertContext != contextId) return;
            if (files.Count > 20) throw new InvalidOperationException("Choose up to 20 images at a time.");

            JsonArray images = [];
            long totalBytes = 0;
            foreach (var file in files)
            {
                if (!CanvasImageTypes.TryGetValue(file.FileType, out string? mimeType))
                    throw new InvalidOperationException($"The image format '{file.FileType}' is not supported.");
                using var stream = await file.OpenStreamForReadAsync();
                long length = stream.Length;
                if (length <= 0 || length > 20 * 1024 * 1024) throw new InvalidOperationException("Choose images no larger than 20 MB each.");
                totalBytes += length;
                if (totalBytes > 32 * 1024 * 1024) throw new InvalidOperationException("Choose images totaling no more than 32 MB.");
                byte[] bytes = new byte[checked((int)length)];
                await stream.ReadExactlyAsync(bytes);
                if (isDisposed || CurrentInsertContext != contextId) return;
                images.Add(new JsonObject { ["fileName"] = file.Name, ["mimeType"] = mimeType, ["base64"] = Convert.ToBase64String(bytes) });
            }
            await InsertContentAsync(contextId, new JsonObject { ["kind"] = "images", ["images"] = images });
            if (!isDisposed) ViewModel.StatusText = files.Count == 1 ? "Image inserted" : $"{files.Count} images inserted";
        }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            if (!isDisposed) ViewModel.StatusText = exception is TimeoutException
                ? "The canvas has not confirmed the image insertion. Check the canvas before trying again."
                : "Could not insert images: " + exception.Message;
        }
        finally { isPickingCanvasImages = false; }
    }
}
