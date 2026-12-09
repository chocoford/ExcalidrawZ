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
        if (existingDestination && options.Destination != "file") throw new IOException(AppText.Get("TheDestinationDrawingIsNo_fb306fa"));
        CancellationToken token = window.AnnotationCancellation;
        window.SetAnnotationSaveStage(AppText.Get("ReadingAnnotations_1657e33"));
        JsonObject snapshot = await window.SnapshotAsync(token);
        window.SetAnnotationSaveStage(AppText.Get("CapturingScreen_2f77d34"));
        DesktopCapture capture = await window.CaptureAnnotationBackgroundAsync(token);
        ScreenAnnotationViewportArea? exportArea = window.AnnotationExportArea;
        if (window.AnnotationCaptureRegion is { } region) capture = await ScreenCaptureService.CropAsync(capture, region);
        double logicalWidth = exportArea?.Width ?? window.CanvasWidth, logicalHeight = exportArea?.Height ?? window.CanvasHeight;
        token.ThrowIfCancellationRequested();
        window.SetAnnotationSaveStage(AppText.Get("PreparingTheImage_faed260"));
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
            window.SetAnnotationSaveStage(AppText.Get("ExportingTheAnnotatedImage_e0dd63d"));
            byte[] rendered = await window.ExportPngAsync(token, scene);
            window.SetAnnotationSaveStage(AppText.Get("EncodingTheImage_43573c8"));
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
                window.SetAnnotationSaveStage(AppText.Get("InsertingIntoTheDrawing_b0b09e2"));
                await InsertSavedAnnotationAsync(window, options.FilePath ?? throw new IOException(AppText.Get("ChooseADrawingFirst_3fad607")), scene, token);
                return "Saved to drawing";
            }
            window.SetAnnotationSaveStage(AppText.Get("SavingToMyFiles_925a88f"));
            scene["appState"]!["viewBackgroundColor"] = "#ffffff";
            ExcalidrawDocument document = ExcalidrawDocument.Parse(scene.ToJsonString());
            await defaultLibraryDocuments.CreateFromDocumentAsync(document, defaultGroupPath, token);
            LoadDefaultLibraryDocuments(); return "Saved to My Files";
        }
        if (options.Destination == "clipboard")
        {
            window.SetAnnotationSaveStage(AppText.Get("CopyingToClipboard_ce83782"));
            await annotationClipboard.PublishAsync(bytes, mime, encoded is not null, token,
                (stage, error) => window.RecordAnnotationSaveEvent(stage, error));
            return "Copied to Clipboard";
        }
        FileSavePicker picker = new() { SuggestedFileName = "Screen annotation" };
        picker.FileTypeChoices.Add(options.Format == "raw" ? "Excalidraw drawing" : options.Format.ToUpperInvariant(), [extension]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, window.NativeHandle);
        if (await picker.PickSaveFileAsync() is not { } file) return null;
        token.ThrowIfCancellationRequested();
        window.SetAnnotationSaveStage(AppText.Get("SavingTheFile_6eaca5a"));
        await documentStore.WriteAsync(file.Path, bytes, token); return "Saved";
    }

    private async Task InsertSavedAnnotationAsync(AuxiliaryCanvasWindow window, string path, JsonObject annotation, CancellationToken token)
    {
        path = Path.GetFullPath(path);
        if (!path.EndsWith(".excalidraw", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
            throw new IOException(AppText.Get("TheDestinationDrawingIsNo_fb306fa"));
        await documentTransitionGate.WaitAsync(token);
        try
        {
            bool active = string.Equals(currentDocumentPath, path, StringComparison.OrdinalIgnoreCase);
            if (active && !await FlushCurrentDocumentAsync()) throw new IOException(AppText.Get("TheCurrentDrawingCouldNot_ea5473e"));
            await documentSaveGate.WaitAsync(token);
            try
            {
                DocumentFileContent original;
                try { original = await documentStore.ReadAsync(path, token); }
                catch (LockedDocumentException)
                {
                    bool unlocked = await window.ShowAnnotationDialogAsync(() => RequestDrawingUnlockAsync(path, AppText.Get("UnlockTheDestinationDrawingTo_1306899"), window.AnnotationXamlRoot, window.NativeHandle, token: token));
                    if (!unlocked) throw new OperationCanceledException("The destination drawing remains locked.");
                    original = await documentStore.ReadAsync(path, token);
                }
                var before = DrawingSceneImporter.Read(original.Content, ".excalidraw");
                JsonObject merged = await AuxiliaryCanvasWindow.InsertAnnotationOffscreenAsync(JsonNode.Parse(before.ToJson())!.AsObject(), annotation, token);
                var after = ExcalidrawDocument.Parse(merged.ToJsonString());
                await DocumentFileAccess.EnsureUnchangedAsync(path, original.Version, token);
                await fileHistoryStore.RecordAsync(path, before, description: "Before screen annotation", token: token);
                string version = await documentStore.ReplaceExistingAsync(path, Encoding.UTF8.GetBytes(after.ToJson()), original.Version, token);
                // The file is committed. UI/thumbnail refresh failures must not make Save retry the insertion.
                try
                {
                    await fileHistoryStore.RecordAsync(path, after, description: "Screen annotation", token: token);
                }
                catch (Exception error) { ViewModel.StatusText = AppText.Get("AnnotationSavedCouldNotUpdate_52baebb") + error.Message; }
                if (active && !isDisposed)
                {
                    try
                    {
                        await LoadDocumentIntoCanvasAsync(path, after);
                        activeCanvasSession.SetDocumentBaseline(after, version);
                        ViewModel.IsDirty = false;
                        ResetFileHistorySession(); QueueFileHistoryRefresh();
                    }
                    catch (Exception error)
                    {
                        // A failed reload must never autosave the pre-insertion scene over the committed file.
                        ResetCurrentDocumentState();
                        if (!isDisposed) ShowPage(MainPage.FileHome);
                        ViewModel.StatusText = AppText.Get("AnnotationSavedReopenTheDrawing_2198318") + error.Message;
                    }
                }
                if (!isDisposed)
                {
                    try { RefreshDocumentAfterSave(path); }
                    catch (Exception error) { ViewModel.StatusText = AppText.Get("AnnotationSavedCouldNotRefresh_27f4716") + error.Message; }
                }
            }
            finally { documentSaveGate.Release(); }
        }
        finally { documentTransitionGate.Release(); }
    }
}
