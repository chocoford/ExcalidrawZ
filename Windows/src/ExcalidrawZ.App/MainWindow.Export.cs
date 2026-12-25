using System.Globalization;
using System.Text;
using System.Text.Json;
using ExcalidrawZ.App.Views;
using ExcalidrawZ.Canvas.Bridge;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Storage.Documents;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private CancellationTokenSource? exportCancellation;
    private ContentDialog? exportDialog;
    private DataTransferManager? exportShareManager;
    private TypedEventHandler<DataTransferManager, DataRequestedEventArgs>? exportShareHandler;

    private bool CanExportDrawing => !isDisposed && currentPage == MainPage.Canvas &&
        ViewModel.IsCanvasReady && canvasHost is not null && pendingDocumentLoad is null && CurrentInsertContext is not null;

    private async void CanvasExportButton_Click(object sender, RoutedEventArgs args)
    {
        if (!RequestRecoveryForCanvasDrawing()) await ShowDrawingExportAsync();
    }

    private async void CanvasExportKeyboardAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (!CanExportDrawing) return;
        args.Handled = true;
        await ShowDrawingExportAsync();
    }

    private async Task<JsonElement> RequestDrawingExportAsync(string context, object payload, CancellationToken token)
    {
        if (!CanExportDrawing || context != CurrentInsertContext) throw new InvalidOperationException(AppText.Get("TheDrawingHasChangedOpen_afd073c"));
        var message = BridgeMessage.Create(BridgeEvents.RequestExport, payload);
        JsonElement result = await canvasHost!.Client.RequestAsync(message, BridgeEvents.DocumentExport, TimeSpan.FromSeconds(60), token);
        if (!CanExportDrawing || result.GetProperty("contextId").GetString() != context || context != CurrentInsertContext)
            throw new InvalidOperationException(AppText.Get("TheDrawingHasChangedOpen_afd073c"));
        return result;
    }

    private async Task ShowDrawingExportAsync(DrawingExportRoute initialRoute = DrawingExportRoute.Home)
    {
        if (!CanExportDrawing || exportDialog is not null || exportCancellation is not null || isInsertDialogOpen ||
            RootGrid.XamlRoot is not { } xamlRoot || CurrentInsertContext is not { } context) return;
        if (documentSyncSession.IsDirty && currentDocumentPath is { } source && !File.Exists(source))
        {
            if (!await FlushCurrentDocumentAsync(recoverMissing: true) ||
                !CanExportDrawing || exportDialog is not null || context != CurrentInsertContext) return;
        }
        using CancellationTokenSource cancellation = new();
        exportCancellation = cancellation;
        double width = Math.Max(280, Math.Min(464, xamlRoot.Size.Width - 64));
        DrawingExportView content = new(ViewModel.DocumentName, currentCollaborationRoom is not null)
        {
            Width = width - 48,
            MaxHeight = Math.Max(200, xamlRoot.Size.Height - 128),
        };
        if (initialRoute != DrawingExportRoute.Home) content.ShowRoute(initialRoute);
        ContentDialog dialog = new()
        {
            XamlRoot = xamlRoot, RequestedTheme = RootGrid.ActualTheme, Content = content,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch,
        };
        dialog.Resources["ContentDialogMaxWidth"] = 1024d;
        dialog.Resources["ContentDialogMinWidth"] = 280d;
        exportDialog = dialog;
        CanvasExportButton.IsEnabled = false;
        JsonElement? snapshot = null;
        byte[]? preparedBytes = null;
        NativePngPlan? preparedPng = null;
        CancellationTokenSource? pngActionCancellation = null;
        List<Task> tasks = [];
        using SemaphoreSlim renderGate = new(1, 1);
        CancellationTokenSource? renderCancellation = null;
        bool capturing = false;

        async Task CaptureAsync()
        {
            if (capturing || cancellation.IsCancellationRequested) return;
            capturing = true;
            content.SetLoading(AppText.Get("PreparingDrawing"));
            try
            {
                await documentTransitionGate.WaitAsync(cancellation.Token);
                try
                {
                    if (!await FlushCurrentDocumentAsync()) throw new IOException(AppText.Get("TheLatestChangesCouldNot_4f70ae1"));
                    var reply = await RequestDrawingExportAsync(context, new { contextId = context, format = "snapshot" }, cancellation.Token);
                    snapshot = ExcalidrawDocument.Parse(reply.GetProperty("document").GetRawText()).Root;
                }
                finally { documentTransitionGate.Release(); }
                if (!cancellation.IsCancellationRequested) content.SetSnapshot(snapshot.Value);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            catch (Exception exception) { if (!cancellation.IsCancellationRequested) content.ShowError(exception.Message); }
            finally { capturing = false; }
        }

        async Task RenderAsync(CancellationTokenSource requestCancellation, bool debounceImage)
        {
            CancellationToken token = requestCancellation.Token;
            DrawingExportRoute route = content.Route;
            string format = route == DrawingExportRoute.Pdf ? "svg" : content.Format;
            string theme = route == DrawingExportRoute.Pdf ? "light" : content.Theme;
            bool background = route == DrawingExportRoute.Pdf || content.WithBackground;
            bool editable = route == DrawingExportRoute.Image && content.EmbedScene;
            int scale = content.ExportScale;
            DrawingPdfOptions pdfOptions = content.PdfOptions;
            preparedBytes = null;
            preparedPng = null;
            content.SetPngDimensions();
            try
            {
                if (route == DrawingExportRoute.Home || snapshot is null) return;
                if (route == DrawingExportRoute.File)
                {
                    preparedBytes = Encoding.UTF8.GetBytes(snapshot.Value.GetRawText());
                    content.SetReady();
                    return;
                }
                content.SetLoading(AppText.Get(route == DrawingExportRoute.Pdf ? "GeneratingPdf" : "PreparingPreview"));
                // Retain the last preview, but disable export actions as soon as its options become stale.
                if (route == DrawingExportRoute.Image && debounceImage)
                    await Task.Delay(TimeSpan.FromMilliseconds(300), token);
                await renderGate.WaitAsync(token);
                try
                {
                    if (route == DrawingExportRoute.Image && format == "png")
                    {
                        NativePngPlan plan = new(snapshot.Value, theme, background, editable, scale);
                        var size = await MeasureNativePngAsync(context, plan, token);
                        token.ThrowIfCancellationRequested();
                        if (size is not null)
                        {
                            content.SetPngDimensions(size.Width, size.Height);
                            if (!size.CanExport)
                                throw new IOException(AppText.Format("exportImagePNGTooLarge",
                                    size.Width.ToString("N0", CultureInfo.CurrentCulture), size.Height.ToString("N0", CultureInfo.CurrentCulture)));
                            BitmapImage? thumbnail = null;
                            try
                            {
                                var preview = await RequestDrawingExportAsync(context, new { contextId = context, document = plan.Document,
                                    format = "png", theme, withBackground = background, embedScene = false, scale = 1, previewMaxDimension = 512 }, token);
                                thumbnail = await DecodeExportPreviewAsync(Convert.FromBase64String(preview.GetProperty("blobData").GetString()!));
                            }
                            catch (Exception) when (!token.IsCancellationRequested) { /* The preview is optional. */ }
                            token.ThrowIfCancellationRequested();
                            preparedPng = plan with { AllowLargeScene = size.IsLarge };
                            content.SetNativePngPreview(thumbnail);
                            return;
                        }
                    }
                    JsonElement result = await RequestDrawingExportAsync(context, new { contextId = context,
                        document = snapshot.Value, format, theme, withBackground = background, embedScene = editable, scale }, token);
                    if (route == DrawingExportRoute.Pdf)
                    {
                        byte[] pdf = await content.CreatePdfAsync(result.GetProperty("svg").GetString()!, pdfOptions, token);
                        token.ThrowIfCancellationRequested();
                        preparedBytes = pdf;
                        content.SetReady();
                        try
                        {
                            await content.LoadPdfPreviewAsync(pdf, token);
                            token.ThrowIfCancellationRequested();
                        }
                        catch (Exception exception)
                        {
                            token.ThrowIfCancellationRequested();
                            System.Diagnostics.Debug.WriteLine($"PDF preview failed after generation: {exception}");
                            content.ShowPdfPreviewFailure(AppText.Get("PdfPreviewUnavailable"));
                        }
                    }
                    else
                    {
                        byte[] bytes = format == "svg" ? Encoding.UTF8.GetBytes(result.GetProperty("svg").GetString()!)
                            : Convert.FromBase64String(result.GetProperty("blobData").GetString()!);
                        JsonElement preview = format == "png" ? result : await RequestDrawingExportAsync(context,
                            new { contextId = context, document = snapshot.Value, format = "png", theme,
                                withBackground = background, embedScene = false, scale = 1 }, token);
                        BitmapImage image = await DecodeExportPreviewAsync(Convert.FromBase64String(preview.GetProperty("blobData").GetString()!));
                        token.ThrowIfCancellationRequested();
                        preparedBytes = bytes;
                        content.SetReady(image);
                        if (result.TryGetProperty("scaleClamped", out var clamped) && clamped.ValueKind == JsonValueKind.True)
                            content.ShowMessage(AppText.Get("TheImageScaleWasReduced_70f7f82"), InfoBarSeverity.Warning);
                    }
                }
                finally { renderGate.Release(); }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception exception) { if (!token.IsCancellationRequested) content.ShowError(exception.Message); }
            finally
            {
                if (ReferenceEquals(renderCancellation, requestCancellation)) renderCancellation = null;
                requestCancellation.Dispose();
            }
        }

        void UpdateDialogLayout()
        {
            if (isDisposed || cancellation.IsCancellationRequested) return;
            double routeWidth = Math.Max(280, Math.Min(content.Route == DrawingExportRoute.Pdf ? 1024 : 464, xamlRoot.Size.Width - 64));
            content.Width = routeWidth - 48;
            content.MaxHeight = Math.Max(200, xamlRoot.Size.Height - 128);
            double preferredHeight = content.Route switch
            {
                DrawingExportRoute.Image => 620,
                DrawingExportRoute.File => 380,
                DrawingExportRoute.Pdf => 680,
                _ => double.NaN,
            };
            content.Height = double.IsNaN(preferredHeight) ? double.NaN : Math.Min(preferredHeight, content.MaxHeight);
        }

        void RootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => UpdateDialogLayout();

        void QueueRender(bool debounceImage = false)
        {
            UpdateDialogLayout();
            renderCancellation?.Cancel();
            renderCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
            tasks.Add(RenderAsync(renderCancellation, debounceImage));
        }

        async Task ExportArchiveAsync()
        {
            if (content.IsActionBusy || cancellation.IsCancellationRequested) return;
            content.SetActionBusy(true);
            bool reporting = true;
            try
            {
                FolderPicker picker = new() { SuggestedStartLocation = PickerLocationId.DocumentsLibrary, CommitButtonText = AppText.Get("ExportArchive_a7232fd") };
                picker.FileTypeFilter.Add("*");
                WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
                StorageFolder? folder = await picker.PickSingleFolderAsync();
                if (folder is null) return;
                if (!await FlushCurrentDocumentAsync() || !await FlushPresentationSettingsAsync()) return;
                int lockedCount = 0;
                foreach (string file in Directory.EnumerateFiles(libraryRootPath, "*.excalidraw", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = System.IO.FileAttributes.ReparsePoint }))
                    if (LockedContentEnvelope.IsLocked(await File.ReadAllBytesAsync(file, cancellation.Token))) lockedCount++;
                ArchiveExportOptions? options = lockedCount == 0 ? new() : await content.RequestArchiveAccessAsync(lockedCount, async () =>
                {
                    if (SavedRecoveryKey() is not { } key) throw new IOException(AppText.Get("EnterYourRecoveryKeyTo_30e7272"));
                    return await Windows.Security.Credentials.UI.UserConsentVerifierInterop.RequestVerificationForWindowAsync(WinRT.Interop.WindowNative.GetWindowHandle(this), AppText.Get("UnlockDrawingsForArchiveExport_b6a2ab6")) == Windows.Security.Credentials.UI.UserConsentVerificationResult.Verified ? key : null;
                }, cancellation.Token);
                if (options is null) return;
                options = options with { DisplayName = path => libraryCatalog.Find(path)?.Name ?? (Directory.Exists(path) ? GetGroupDisplayName(path) : Path.GetFileNameWithoutExtension(path)) };
                var progress = new Progress<ArchiveExportProgress>(value =>
                {
                    if (reporting && !cancellation.IsCancellationRequested) content.UpdateArchiveProgress(value.Completed, value.Total);
                });
                ArchiveExportResult result = await LibraryArchiveExporter.ExportAsync(libraryRootPath, folder.Path, options, progress, cancellation.Token);
                content.SetReady();
                content.ShowMessage(result.FailedFiles.Count == 0 ? AppText.Format("ExportedDrawings_7d3e956", result.Exported) + (result.SkippedLocked > 0 ? AppText.Format("SkippedLockedDrawings_ba77ea3", result.SkippedLocked) : "")
                    : AppText.Format("ExportedDrawingsFilesCouldNot_a5d9404", result.Exported, result.FailedFiles.Count),
                    result.FailedFiles.Count == 0 ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
                ViewModel.StatusText = AppText.Format("ArchiveSavedTo_58fdc06", result.FolderPath);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            catch (Exception exception) { if (!cancellation.IsCancellationRequested) content.ShowMessage(exception.Message, InfoBarSeverity.Error); }
            finally
            {
                reporting = false;
                if (!isDisposed && !cancellation.IsCancellationRequested)
                {
                    content.EndArchiveProgress();
                    content.SetActionBusy(false);
                }
            }
        }

        async Task PerformActionAsync(DrawingExportAction action)
        {
            if (content.IsActionBusy || cancellation.IsCancellationRequested) return;
            if (action == DrawingExportAction.Open && content.Route != DrawingExportRoute.Pdf) return;
            content.SetActionBusy(true);
            NativePngPlan? pngPlan = preparedPng;
            using var actionCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
            if (pngPlan is not null) pngActionCancellation = actionCancellation;
            var actionToken = actionCancellation.Token;
            try
            {
                if (preparedBytes is null && pngPlan is null) return;
                string name = ExportFileName(content.FileName, content.FileExtension);
                if (action == DrawingExportAction.Print)
                {
                    content.ShowPrintDialog();
                }
                else if (action == DrawingExportAction.Save)
                {
                    FileSavePicker picker = new() { SuggestedFileName = name, SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
                    picker.FileTypeChoices.Add(content.Route == DrawingExportRoute.Image ? content.Format.ToUpperInvariant() + " image"
                        : content.Route == DrawingExportRoute.Pdf ? "PDF document" : "Excalidraw drawing", [content.FileExtension]);
                    WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
                    StorageFile? destination = await picker.PickSaveFileAsync();
                    if (destination is null) return;
                    if (currentDocumentPath is { } activePath && string.Equals(activePath, destination.Path, StringComparison.OrdinalIgnoreCase))
                        throw new IOException(AppText.Get("ChooseADifferentFileName_7507188"));
                    await WriteActionOutputAsync(destination.Path);
                    content.ShowMessage(AppText.Get("Saved"));
                    ViewModel.StatusText = AppText.Format("Exported_09eeed2", name);
                }
                else
                {
                    string directory = Path.Combine(Path.GetTempPath(), "ExcalidrawZ", "Exports", Guid.NewGuid().ToString("N"));
                    string path = Path.Combine(directory, name);
                    await WriteActionOutputAsync(path);
                    StorageFile file = await StorageFile.GetFileFromPathAsync(path);
                    bool png = content.Route == DrawingExportRoute.Image && content.Format == "png";
                    string? text = content.Route == DrawingExportRoute.Image && content.Format == "svg" ? Encoding.UTF8.GetString(preparedBytes!) : null;
                    if (action == DrawingExportAction.Copy)
                    {
                        DataPackage data = new() { RequestedOperation = DataPackageOperation.Copy };
                        SetExportShareData(data, file, png, text);
                        Clipboard.SetContent(data);
                        Clipboard.Flush();
                        content.ShowMessage(AppText.Get("Copied"));
                    }
                    else if (action == DrawingExportAction.Open)
                    {
                        if (!await Windows.System.Launcher.LaunchFileAsync(file))
                            throw new IOException(AppText.Get("WindowsCouldNotOpenThe_769f42f"));
                    }
                    else ShowExportShare(file, png, text);
                }
            }
            catch (OperationCanceledException) when (actionToken.IsCancellationRequested) { }
            catch (Exception exception) { if (!cancellation.IsCancellationRequested) content.ShowMessage(exception.Message, InfoBarSeverity.Error); }
            finally
            {
                pngActionCancellation = null;
                if (!isDisposed && !cancellation.IsCancellationRequested)
                {
                    content.EndNativePngProgress();
                    content.SetActionBusy(false);
                }
            }

            Task WriteActionOutputAsync(string path) => pngPlan is null
                ? documentStore.WriteAsync(path, preparedBytes!, actionToken)
                : WriteNativePngAsync(path, context, pngPlan, content.SetNativePngProgress, actionToken);
        }

        content.CloseRequested += (_, _) => dialog.Hide();
        content.OptionsChanged += (_, _) => QueueRender(debounceImage: content.Route == DrawingExportRoute.Image);
        content.RetryRequested += (_, _) => { if (snapshot is null) tasks.Add(CaptureAsync()); else QueueRender(); };
        content.ArchiveRequested += (_, _) => tasks.Add(ExportArchiveAsync());
        content.InviteRequested += (_, _) =>
        {
            if (currentCollaborationRoom is not { } room) return;
            DataPackage data = new(); data.SetText(new ExcalidrawZ.Domain.Collaboration.CollaborationRoomLink(room.RoomId, room.Name).AppInvitationUrl); Clipboard.SetContent(data);
            content.ShowMessage(AppText.Get("InvitationLinkCopied_332973e"));
        };
        content.ActionRequested += (_, action) => tasks.Add(PerformActionAsync(action));
        content.CancelPngRequested += (_, _) => pngActionCancellation?.Cancel();
        dialog.Opened += (_, _) => tasks.Add(CaptureAsync());
        dialog.Closing += (_, args) =>
        {
            if (!content.IsActionBusy || isDisposed) return;
            args.Cancel = true;
            pngActionCancellation?.Cancel();
        };
        dialog.Closed += (_, _) => cancellation.Cancel();
        xamlRoot.Changed += RootChanged;
        try { await dialog.ShowAsync(); }
        catch (Exception exception) { if (!isDisposed) ViewModel.StatusText = AppText.Format("ExportFailed_1385b5e", exception.Message); }
        finally
        {
            xamlRoot.Changed -= RootChanged;
            await cancellation.CancelAsync();
            await Task.WhenAll(tasks);
            await content.CloseAsync();
            exportCancellation = null;
            exportDialog = null;
            if (!isDisposed) CanvasExportButton.IsEnabled = ViewModel.IsCanvasReady;
        }
    }

    private static string ExportFileName(string name, string extension)
    {
        string value = string.Concat(name.Select(character => Path.GetInvalidFileNameChars().Contains(character) ? '_' : character)).Trim().TrimEnd('.');
        if (value.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) value = value[..^extension.Length];
        return (string.IsNullOrWhiteSpace(value) ? "Untitled" : value) + extension;
    }

    private static async Task<BitmapImage> DecodeExportPreviewAsync(byte[] bytes)
    {
        using InMemoryRandomAccessStream stream = new();
        using (DataWriter writer = new(stream.GetOutputStreamAt(0))) { writer.WriteBytes(bytes); await writer.StoreAsync(); writer.DetachStream(); }
        stream.Seek(0);
        BitmapImage image = new();
        await image.SetSourceAsync(stream);
        return image;
    }

    private static void SetExportShareData(DataPackage data, StorageFile file, bool png, string? svg)
    {
        data.Properties.Title = file.DisplayName;
        data.SetStorageItems([file]);
        if (png) data.SetBitmap(RandomAccessStreamReference.CreateFromFile(file));
        if (svg is not null) data.SetText(svg);
    }

    private void ShowExportShare(StorageFile file, bool png, string? svg)
    {
        nint handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (exportShareManager is not null && exportShareHandler is not null) exportShareManager.DataRequested -= exportShareHandler;
        exportShareManager = DataTransferManagerInterop.GetForWindow(handle);
        exportShareHandler = (_, args) => SetExportShareData(args.Request.Data, file, png, svg);
        exportShareManager.DataRequested += exportShareHandler;
        DataTransferManagerInterop.ShowShareUIForWindow(handle);
    }

    private void DisposeDrawingExport()
    {
        exportCancellation?.Cancel();
        exportDialog?.Hide();
        if (exportShareManager is not null && exportShareHandler is not null) exportShareManager.DataRequested -= exportShareHandler;
        exportShareManager = null;
        exportShareHandler = null;
    }
}
