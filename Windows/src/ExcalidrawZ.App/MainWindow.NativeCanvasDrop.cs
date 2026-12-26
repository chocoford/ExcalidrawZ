using System.Text;
using System.Text.Json;
using ExcalidrawZ.App.Views;
using ExcalidrawZ.Canvas.Bridge;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Domain.Libraries;
using ExcalidrawZ.Storage.Documents;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private ContentDialog? nativeDropDialog;

    private async Task HandleNativeCanvasDropAsync(JsonElement payload, CanvasSession session)
    {
        if (!Guid.TryParse(payload.GetProperty("id").GetString(), out Guid id)) return;
        string? context = payload.GetProperty("contextId").GetString();
        bool IsCurrent() => !isDisposed && currentPage == MainPage.Canvas && ViewModel.IsCanvasReady &&
            ReferenceEquals(activeCanvasSession, session) && context is not null && context == CurrentInsertContext &&
            pendingDocumentLoad is null && securityLockedDocumentPath is null;
        void ReleaseFile()
        {
            if (isDisposed) return;
            try { session.Host.Send(BridgeMessage.Create(BridgeEvents.ReleaseNativeDrop, new { id })); }
            catch (Exception error) { System.Diagnostics.Debug.WriteLine(error.Message); }
        }

        if (!IsCurrent() || isInsertDialogOpen || importLibraryCancellation is not null || exportDialog is not null)
        { ReleaseFile(); return; }

        string fileName = Path.GetFileName(payload.GetProperty("fileName").GetString()) ?? "";
        string extension = Path.GetExtension(fileName).ToLowerInvariant();
        int limit = extension switch
        {
            ".excalidraw" => DrawingSceneImporter.MaximumBytes,
            ".excalidrawlib" => ExcalidrawLibraryDocument.MaxFileBytes,
            ".pdf" => 20 * 1024 * 1024,
            _ => 0,
        };
        if (!payload.GetProperty("size").TryGetInt32(out int size) || size <= 0 || size > limit)
        { ReleaseFile(); return; }

        using CancellationTokenSource cancellation = new(TimeSpan.FromMinutes(2));
        CancellationToken token = cancellation.Token;
        StackPanel body = new() { Spacing = 14, Width = Math.Max(232, Math.Min(490, RootGrid.XamlRoot.Size.Width - 112)) };
        TextBlock title = new() { Text = AppText.Get("ReadingFile_509b5cf"), FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
        Grid header = new() { ColumnDefinitions = { new() { Width = new(1, GridUnitType.Star) }, new() { Width = GridLength.Auto } } };
        header.Children.Add(title);
        Button close = new() { Content = new FontIcon { Glyph = "\uE711", FontSize = 14 }, Style = (Style)Application.Current.Resources["SubtleButtonStyle"] };
        AutomationProperties.SetName(close, AppText.Get("Close")); Grid.SetColumn(close, 1); header.Children.Add(close);
        body.Children.Add(header);
        body.Children.Add(new TextBlock { Text = fileName, TextWrapping = TextWrapping.Wrap });
        ProgressBar progress = new() { Maximum = size }; body.Children.Add(progress);
        ContentDialog dialog = new() { XamlRoot = RootGrid.XamlRoot, RequestedTheme = RootGrid.ActualTheme, Content = body, CloseButtonText = AppText.Get("Cancel") };
        close.Click += (_, _) => dialog.Hide();
        bool handoff = false, isDrawingReady = false;
        dialog.Closing += (_, _) => { if (!handoff && !isDrawingReady) cancellation.Cancel(); };
        isInsertDialogOpen = true;
        nativeDropDialog = dialog;
        Task<ContentDialogResult>? display = null;
        try
        {
            display = dialog.ShowAsync().AsTask();
            byte[] bytes = await ReadNativeDropAsync(id, size, session, progress, IsCurrent, token);
            ReleaseFile();
            token.ThrowIfCancellationRequested();
            if (!IsCurrent()) return;
            if (extension != ".excalidraw")
            {
                handoff = true; dialog.Hide(); await display;
                if (!IsCurrent()) return;
                if (extension == ".pdf")
                {
                    double? x = Coordinate("sceneX"), y = Coordinate("sceneY");
                    await ShowPdfInsertDialogAsync(context!, new(fileName, bytes, x, y));
                    double? Coordinate(string key) => payload.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number &&
                        value.TryGetDouble(out double coordinate) && double.IsFinite(coordinate) ? coordinate : null;
                }
                else await ConfirmLibraryImportAsync([new(Guid.NewGuid(), Path.GetFileNameWithoutExtension(fileName),
                    ExcalidrawLibraryDocument.Parse(Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF')))], canCommit: IsCurrent);
                return;
            }

            var drawing = await Task.Run(() => DrawingSceneImporter.Read(bytes, extension), token);
            title.Text = AppText.Get("ImportDrawing_ba86c07");
            progress.IsIndeterminate = true;
            ImageSource? preview = null;
            try { preview = await CreateCanvasDocumentPreviewAsync(drawing.Root, GetEffectiveTheme(), true, 600, token); }
            catch (Exception error) when (error is not OperationCanceledException)
            { System.Diagnostics.Debug.WriteLine($"Could not preview dropped drawing: {error.Message}"); }
            if (!IsCurrent() || token.IsCancellationRequested) return;
            body.Children.Remove(progress);
            body.Children.Add(preview is not null
                ? new Image { Source = preview, MaxHeight = Math.Max(80, Math.Min(220, RootGrid.XamlRoot.Size.Height - 250)), Stretch = Stretch.Uniform }
                : new TextBlock { Text = AppText.Get("PreviewUnavailable_b99fa6c"), TextWrapping = TextWrapping.Wrap });
            string? target = currentCollaborationRoom is null ? currentDocumentPath : null;
            string? importFolder = ShowsMyFiles ? defaultGroupPath : CanCreateDrawingHere ? activeGroupPath : null;
            body.Children.Add(new TextBlock { Text = target is not null
                ? AppText.Format("ImportANewDrawingOr_79dd30b", Path.GetFileNameWithoutExtension(target))
                : AppText.Get("ImportThisDrawingToMy_6c7a2fe"), TextWrapping = TextWrapping.Wrap });
            dialog.PrimaryButtonText = importFolder is null ? string.Empty : AppText.Get("ImportAsNewDrawing_54822b8");
            if (target is not null) dialog.SecondaryButtonText = AppText.Get("ReplaceCurrentDrawing_e1f6030");
            DialogButtonRoles.Apply(dialog);
            isDrawingReady = true;
            var action = await display;
            if (!IsCurrent() || token.IsCancellationRequested) return;
            if (action == ContentDialogResult.Primary && importFolder is not null && IsDrawingVisible(importFolder))
            {
                if (!await FlushCurrentDocumentAsync() || !IsCurrent()) return;
                var created = await defaultLibraryDocuments.CreateNamedDocumentAsync(drawing,
                    Path.GetFileNameWithoutExtension(fileName), importFolder, token);
                if (libraryWorkspace.IsInLibrary(importFolder)) LoadDefaultLibraryDocuments();
                else { QueueCloudUpload(created.Path); await RefreshLinkedDocumentFolderAsync(created.Path); }
                if (IsCurrent()) await OpenDocumentAsync(created.Path);
            }
            else if (action == ContentDialogResult.Secondary && target is not null)
                await ReplaceWithDroppedDrawingAsync(target, drawing, IsCurrent);
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (display is { IsCompleted: false }) { dialog.Hide(); await display; }
            if (!isDisposed) await ShowErrorDialogAsync(AppText.Get("CouldnTImportTheDropped_b806899"), error.Message);
        }
        finally
        {
            ReleaseFile();
            if (display is { IsCompleted: false }) { dialog.Hide(); await display; }
            nativeDropDialog = null;
            isInsertDialogOpen = false;
        }
    }

    private static async Task<byte[]> ReadNativeDropAsync(Guid id, int size, CanvasSession session, ProgressBar progress,
        Func<bool> isCurrent, CancellationToken token)
    {
        const int chunkSize = 128 * 1024;
        byte[] bytes = new byte[size];
        for (int offset = 0; offset < size; offset += chunkSize)
        {
            token.ThrowIfCancellationRequested();
            if (!isCurrent()) throw new OperationCanceledException();
            int length = Math.Min(chunkSize, size - offset);
            var reply = await session.Host.Client.RequestAsync(BridgeMessage.Create(BridgeEvents.ReadNativeDrop, new { id, offset, length }),
                BridgeEvents.NativeDropChunk, TimeSpan.FromSeconds(10), token);
            if (reply.GetProperty("id").GetGuid() != id || reply.GetProperty("offset").GetInt32() != offset ||
                !Convert.TryFromBase64String(reply.GetProperty("base64").GetString()!, bytes.AsSpan(offset, length), out int written) || written != length)
                throw new InvalidDataException("The dropped file was incomplete.");
            progress.Value = offset + length;
        }
        return bytes;
    }

    private async Task ReplaceWithDroppedDrawingAsync(string path, ExcalidrawDocument drawing, Func<bool> isCurrent)
    {
        await documentTransitionGate.WaitAsync();
        try
        {
            if (!isCurrent() || !await FlushCurrentDocumentAsync() || !isCurrent()) return;
            await documentSaveGate.WaitAsync();
            try
            {
                if (!isCurrent()) return;
                string version = currentDocumentDiskVersion ?? throw new IOException(AppText.Get("TheDrawingCouldNotBe_42d5460"));
                long? protectedAccess = IsProtectedDrawing(path) ? documentStore.CaptureReadAccess(path) : null;
                try
                {
                    await new FileHistoryRestorer(fileHistoryStore, documentStore).RestoreAsync(path, drawing, version, async (document, newVersion) =>
                    {
                        if (protectedAccess is { } access) documentStore.EnsureReadAccess(path, access);
                        await LoadDocumentIntoCanvasAsync(path, document);
                        if (protectedAccess is { } activeAccess) documentStore.EnsureReadAccess(path, activeAccess);
                        activeCanvasSession.SetDocumentBaseline(document, newVersion);
                        ViewModel.IsDirty = false;
                    });
                }
                catch (FileHistoryRestoreException error) when (!error.OriginalRestored && securityLockedDocumentPath is null)
                {
                    ResetCurrentDocumentState();
                    if (!isDisposed) ShowPage(MainPage.FileHome);
                    throw;
                }
                ResetFileHistorySession();
                RefreshCanvasDrawingSettingsFromDocument();
                RefreshDocumentAfterSave(path);
            }
            finally { documentSaveGate.Release(); }
        }
        finally { documentTransitionGate.Release(); }
    }
}
