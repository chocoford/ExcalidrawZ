using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Domain.Preferences;
using Windows.Storage.Pickers;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private async Task<string?> SaveScreenAnnotationAsync(AuxiliaryCanvasWindow window, ScreenAnnotationPreferences options)
    {
        CancellationToken token = window.AnnotationCancellation;
        window.SetAnnotationSaveStage("Reading annotations");
        JsonObject snapshot = await window.SnapshotAsync(token);
        window.SetAnnotationSaveStage("Capturing screen");
        DesktopCapture capture = await window.CaptureAnnotationBackgroundAsync(token);
        ScreenAnnotationViewportArea? exportArea = window.AnnotationExportArea;
        if (window.AnnotationCaptureRegion is { } region) capture = await ScreenCaptureService.CropAsync(capture, region);
        double logicalWidth = exportArea?.Width ?? window.CanvasWidth, logicalHeight = exportArea?.Height ?? window.CanvasHeight;
        token.ThrowIfCancellationRequested();
        window.SetAnnotationSaveStage("Preparing the image");
        JsonObject scene = ScreenAnnotationDocumentFactory.Create(snapshot, capture.Png, capture.Width, capture.Height,
            window.CanvasWidth, window.CanvasHeight, exportArea);
        byte[] bytes; string mime; string extension;
        ScreenAnnotationImage? encoded = null;
        if (options.Format == "raw")
        {
            if (options.Quality != "original")
            {
                JsonObject background = scene["elements"]!.AsArray().OfType<JsonObject>().First(element => element["type"]?.ToString() == "image" && element["locked"]?.GetValue<bool>() == true);
                string originalId = background["fileId"]!.ToString();
                var image = await ScreenAnnotationImageEncoder.EncodeAsync(capture.Png, "jpeg", options.Quality, logicalWidth, logicalHeight, token);
                string id = Convert.ToHexStringLower(SHA256.HashData(image.Bytes));
                JsonObject files = scene["files"]!.AsObject();
                JsonObject replacement = files[originalId]!.DeepClone().AsObject();
                replacement["id"] = id; replacement["mimeType"] = image.MimeType;
                replacement["dataURL"] = $"data:{image.MimeType};base64," + Convert.ToBase64String(image.Bytes);
                files[id] = replacement;
                foreach (JsonObject element in scene["elements"]!.AsArray().OfType<JsonObject>())
                    if (element["fileId"]?.ToString() == originalId) element["fileId"] = id;
                files.Remove(originalId);
            }
            bytes = Encoding.UTF8.GetBytes(scene.ToJsonString()); mime = "application/vnd.excalidraw+json"; extension = ".excalidraw";
        }
        else
        {
            window.SetAnnotationSaveStage("Exporting the annotated image");
            byte[] rendered = await window.ExportPngAsync(token, scene);
            window.SetAnnotationSaveStage("Encoding the image");
            encoded = await ScreenAnnotationImageEncoder.EncodeAsync(rendered, options.Format, options.Quality,
                logicalWidth, logicalHeight, token);
            bytes = encoded.Bytes; mime = encoded.MimeType; extension = options.Format == "jpeg" ? ".jpg" : ".png";
        }
        token.ThrowIfCancellationRequested();
        if (allowWindowClose || isClosingAfterFlush) throw new OperationCanceledException("The application is closing.");
        if (options.Destination == "my-files")
        {
            window.SetAnnotationSaveStage("Saving to My Files");
            ExcalidrawDocument document = encoded is null ? ExcalidrawDocument.Parse(Encoding.UTF8.GetString(bytes)) :
                ImageDrawingFactory.Create(encoded.Bytes, encoded.Width, encoded.Height, mimeType: encoded.MimeType);
            await defaultLibraryDocuments.CreateFromDocumentAsync(document, defaultGroupPath, token);
            LoadDefaultLibraryDocuments(); return "Saved to My Files";
        }
        if (options.Destination == "clipboard")
        {
            window.SetAnnotationSaveStage("Copying to Clipboard");
            await annotationClipboard.PublishAsync(bytes, mime, encoded is not null, token, window.RecordAnnotationSaveEvent);
            return "Copied to Clipboard";
        }
        FileSavePicker picker = new() { SuggestedFileName = "Screen annotation" };
        picker.FileTypeChoices.Add(options.Format == "raw" ? "Excalidraw drawing" : options.Format.ToUpperInvariant(), [extension]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, window.NativeHandle);
        if (await picker.PickSaveFileAsync() is not { } file) return null;
        token.ThrowIfCancellationRequested();
        window.SetAnnotationSaveStage("Saving the file");
        await documentStore.WriteAsync(file.Path, bytes, token); return "Saved";
    }
}
