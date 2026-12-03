using System.Text;
using System.Text.Json.Nodes;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Domain.Preferences;
using ExcalidrawZ.Storage.Documents;
using Windows.Storage.Pickers;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private async Task<string?> SaveScreenAnnotationAsync(AuxiliaryCanvasWindow window, ScreenAnnotationPreferences options)
    {
        bool existingDestination = options.Destination == "file";
        options = ResolveAnnotationDestinations(options);
        if (existingDestination && options.Destination != "file") throw new IOException("The destination drawing is no longer available. Choose another drawing.");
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
                var image = await ScreenAnnotationImageEncoder.EncodeAsync(capture.Png, "jpeg", options.Quality, logicalWidth, logicalHeight, token);
                scene = await window.CreateAnnotationDocumentAsync(new(image.Bytes, image.Width, image.Height, capture.Bounds), image.MimeType, "raw", token);
            }
            else scene = await window.CreateAnnotationDocumentAsync(capture, "image/png", "raw", token);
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
        if (options.Destination is "my-files" or "file")
        {
            if (encoded is not null)
                scene = await window.CreateAnnotationDocumentAsync(new(encoded.Bytes, encoded.Width, encoded.Height, capture.Bounds), mime, "bitmap", token);
            if (options.Destination == "file")
            {
                window.SetAnnotationSaveStage("Inserting into the drawing");
                await InsertSavedAnnotationAsync(window, options.FilePath ?? throw new IOException("Choose a drawing first."), scene, token);
                return "Saved to drawing";
            }
            window.SetAnnotationSaveStage("Saving to My Files");
            scene["appState"]!["viewBackgroundColor"] = "#ffffff";
            ExcalidrawDocument document = ExcalidrawDocument.Parse(scene.ToJsonString());
            await defaultLibraryDocuments.CreateFromDocumentAsync(document, defaultGroupPath, token);
            LoadDefaultLibraryDocuments(); return "Saved to My Files";
        }
        if (options.Destination == "clipboard")
        {
            window.SetAnnotationSaveStage("Copying to Clipboard");
            await annotationClipboard.PublishAsync(bytes, mime, encoded is not null, token,
                (stage, error) => window.RecordAnnotationSaveEvent(stage, error));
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

    private async Task InsertSavedAnnotationAsync(AuxiliaryCanvasWindow window, string path, JsonObject annotation, CancellationToken token)
    {
        path = Path.GetFullPath(path);
        if (!path.EndsWith(".excalidraw", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
            throw new IOException("The destination drawing is no longer available. Choose another drawing.");
        await documentTransitionGate.WaitAsync(token);
        try
        {
            bool active = string.Equals(currentDocumentPath, path, StringComparison.OrdinalIgnoreCase);
            if (active && !await FlushCurrentDocumentAsync("beforeAnnotationInsert")) throw new IOException("The current drawing could not be saved.");
            await documentSaveGate.WaitAsync(token);
            try
            {
                DocumentFileContent original;
                try { original = await documentStore.ReadAsync(path, token); }
                catch (LockedDocumentException)
                {
                    bool unlocked = await window.ShowAnnotationDialogAsync(() => RequestDrawingUnlockAsync(path, "Unlock the destination drawing to insert the annotation.", window.AnnotationXamlRoot, window.NativeHandle, token: token));
                    if (!unlocked) throw new OperationCanceledException("The destination drawing remains locked.");
                    original = await documentStore.ReadAsync(path, token);
                }
                var before = DrawingSceneImporter.Read(original.Content, ".excalidraw");
                JsonObject merged = await AuxiliaryCanvasWindow.InsertAnnotationOffscreenAsync(JsonNode.Parse(before.ToJson())!.AsObject(), annotation, token);
                var after = ExcalidrawDocument.Parse(merged.ToJsonString());
                await DocumentFileAccess.EnsureUnchangedAsync(path, original.Version, token);
                await fileHistoryStore.RecordAsync(path, before, description: "Before screen annotation", token: token);
                await DocumentFileAccess.EnsureUnchangedAsync(path, original.Version, token);
                string version = await documentStore.WriteWithVersionAsync(path, Encoding.UTF8.GetBytes(after.ToJson()), token);
                // The file is committed. UI/thumbnail refresh failures must not make Save retry the insertion.
                try
                {
                    await fileHistoryStore.RecordAsync(path, after, description: "Screen annotation", token: token);
                }
                catch (Exception error) { ViewModel.StatusText = "Annotation saved. Could not update file history: " + error.Message; }
                if (active && !isDisposed)
                {
                    try
                    {
                        await LoadDocumentIntoCanvasAsync(path, after);
                        currentDocumentBase = after; currentDocumentDiskVersion = version; ViewModel.IsDirty = false;
                        ResetFileHistorySession(); QueueFileHistoryRefresh();
                    }
                    catch (Exception error)
                    {
                        // A failed reload must never autosave the pre-insertion scene over the committed file.
                        ResetCurrentDocumentState();
                        if (!isDisposed) ShowPage(MainPage.FileHome);
                        ViewModel.StatusText = "Annotation saved. Reopen the drawing to refresh it: " + error.Message;
                    }
                }
                if (!isDisposed)
                {
                    try { RefreshDocumentAfterSave(path); }
                    catch (Exception error) { ViewModel.StatusText = "Annotation saved. Could not refresh the preview: " + error.Message; }
                }
            }
            finally { documentSaveGate.Release(); }
        }
        finally { documentTransitionGate.Release(); }
    }
}
