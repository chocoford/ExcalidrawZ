using ExcalidrawZ.App.ViewModels;
using ExcalidrawZ.Canvas.Bridge;
using ExcalidrawZ.Domain.Documents;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private const int FileCoverMaxPixelSize = 720;

    private sealed record FileCoverRequest(
        SidebarDocumentItem Document,
        string Theme,
        int Generation,
        long Revision);

    private readonly Queue<FileCoverRequest> pendingFileCovers = new();
    private readonly HashSet<string> queuedFileCoverPaths = new(StringComparer.OrdinalIgnoreCase);
    private FileCoverRequest? activeFileCover;
    private string? activeFileCoverCorrelationId;
    private CancellationTokenSource? activeFileCoverTimeout;
    private bool isPreparingFileCover;
    private bool currentDocumentCoverNeedsRefresh;
    private int fileCoverGeneration;

    private void QueueMissingFileCovers(bool resetForTheme = false)
    {
        if (resetForTheme)
        {
            fileCoverGeneration++;
            pendingFileCovers.Clear();
            queuedFileCoverPaths.Clear();
        }

        string theme = GetEffectiveTheme();
        foreach (SidebarDocumentItem document in ViewModel.RecentDocuments)
        {
            bool isActiveRequest = activeFileCover is not null &&
                ReferenceEquals(activeFileCover.Document, document) &&
                activeFileCover.Generation == fileCoverGeneration &&
                activeFileCover.Revision == document.CoverRevision &&
                string.Equals(activeFileCover.Theme, theme, StringComparison.Ordinal);
            if (document.CoverTheme == theme ||
                isActiveRequest ||
                !queuedFileCoverPaths.Add(document.Path))
            {
                continue;
            }

            pendingFileCovers.Enqueue(new FileCoverRequest(
                document,
                theme,
                fileCoverGeneration,
                document.CoverRevision));
        }

        TryStartNextFileCover();
    }

    private bool CanGenerateFileCovers => !isDisposed && canvasHost is not null &&
        // Preview export renders the supplied saved scene offscreen; it is safe while another file is visible.
        ViewModel.IsCanvasReady &&
        pendingDocumentLoad is null && pendingDocumentSnapshot is null;

    private void TryStartNextFileCover()
    {
        if (!CanGenerateFileCovers ||
            activeFileCover is not null ||
            isPreparingFileCover)
        {
            return;
        }

        _ = StartNextFileCoverAsync();
    }

    private async Task StartNextFileCoverAsync()
    {
        isPreparingFileCover = true;
        try
        {
            while (pendingFileCovers.TryDequeue(out FileCoverRequest? request))
            {
                queuedFileCoverPaths.Remove(request.Document.Path);
                SidebarDocumentItem? currentDocument = ViewModel.RecentDocuments.FirstOrDefault(
                    document => string.Equals(document.Path, request.Document.Path, StringComparison.OrdinalIgnoreCase));
                if (request.Generation != fileCoverGeneration ||
                    currentDocument is null || currentDocument.CoverTheme == request.Theme)
                {
                    continue;
                }

                request = request with { Document = currentDocument, Revision = currentDocument.CoverRevision };
                try
                {
                    string json = await File.ReadAllTextAsync(request.Document.Path);
                    if (!IsFileCoverCurrent(request)) continue;
                    if (!CanGenerateFileCovers)
                    {
                        if (queuedFileCoverPaths.Add(request.Document.Path)) pendingFileCovers.Enqueue(request);
                        return;
                    }
                    ExcalidrawDocument document = ExcalidrawDocument.Parse(json);
                    BridgeMessage message = BridgeMessage.Create(
                        BridgeEvents.RequestPreview,
                        new
                        {
                            document = document.Root,
                            theme = request.Theme,
                        });

                    activeFileCover = request;
                    activeFileCoverCorrelationId = message.MessageId;
                    activeFileCoverTimeout = new();
                    _ = ExpireFileCoverAsync(message.MessageId, activeFileCoverTimeout.Token);
                    canvasHost!.Send(message);
                    return;
                }
                catch (Exception)
                {
                    if (ReferenceEquals(activeFileCover, request)) CompleteActiveFileCover();
                    // A malformed or unavailable file should not block the remaining previews.
                }
            }
        }
        finally
        {
            isPreparingFileCover = false;
        }
    }

    private async Task HandleFileCoverAsync(BridgeMessage message)
    {
        if (message.CorrelationId is null ||
            !string.Equals(
                message.CorrelationId,
                activeFileCoverCorrelationId,
                StringComparison.Ordinal))
        {
            return;
        }

        FileCoverRequest? request = activeFileCover;
        CompleteActiveFileCover();
        try
        {
            if (request is null ||
                !IsFileCoverCurrent(request) ||
                !message.Payload.TryGetProperty("blobData", out var blobDataElement))
            {
                return;
            }

            string? blobData = blobDataElement.GetString();
            if (string.IsNullOrWhiteSpace(blobData))
            {
                return;
            }

            byte[] bytes = Convert.FromBase64String(blobData);
            using InMemoryRandomAccessStream stream = new();
            using (DataWriter writer = new(stream.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(bytes);
                await writer.StoreAsync();
                writer.DetachStream();
            }

            stream.Seek(0);
            BitmapImage image = new();
            ConfigureCoverDecodeSize(image, message.Payload);
            await image.SetSourceAsync(stream);
            if (IsFileCoverCurrent(request) && request.Document.TrySetCover(image, request.Theme, request.Revision) &&
                activeFileOpenTransition is { } transition &&
                IsCurrentFileOpenTransition(transition) && transition.OpenGeneration == documentOpenRequestGeneration &&
                string.Equals(transition.FileId, request.Document.Path, StringComparison.OrdinalIgnoreCase))
            {
                // The transition may have started with the retained older cover while this render was pending.
                FileOpenTransitionCover.Source = image;
            }
        }
        catch (Exception)
        {
            // Keep the previous complete cover when a replacement cannot be decoded.
        }
        finally
        {
            TryStartNextFileCover();
        }
    }

    private bool HandleFileCoverError(string? correlationId)
    {
        if (correlationId is null ||
            !string.Equals(
                correlationId,
                activeFileCoverCorrelationId,
                StringComparison.Ordinal))
        {
            return false;
        }

        CompleteActiveFileCover();
        TryStartNextFileCover();
        return true;
    }

    private void CompleteActiveFileCover()
    {
        activeFileCoverTimeout?.Cancel();
        activeFileCoverTimeout?.Dispose();
        activeFileCoverTimeout = null;
        activeFileCover = null;
        activeFileCoverCorrelationId = null;
    }

    private async Task ExpireFileCoverAsync(string correlationId, CancellationToken cancellationToken)
    {
        try { await Task.Delay(BridgeRequestTimeout, cancellationToken); }
        catch (OperationCanceledException) { return; }

        if (!string.Equals(correlationId, activeFileCoverCorrelationId, StringComparison.Ordinal)) return;
        CompleteActiveFileCover();
        TryStartNextFileCover();
    }

    private bool IsFileCoverCurrent(FileCoverRequest request) => !isDisposed &&
        request.Generation == fileCoverGeneration && request.Revision == request.Document.CoverRevision &&
        ViewModel.RecentDocuments.Contains(request.Document);

    private static void ConfigureCoverDecodeSize(BitmapImage image, System.Text.Json.JsonElement payload)
    {
        if (!payload.TryGetProperty("width", out var widthElement) ||
            !widthElement.TryGetInt32(out int width) ||
            !payload.TryGetProperty("height", out var heightElement) ||
            !heightElement.TryGetInt32(out int height) ||
            width <= 0 ||
            height <= 0)
        {
            return;
        }

        if (Math.Max(width, height) <= FileCoverMaxPixelSize)
        {
            return;
        }

        if (width >= height)
        {
            image.DecodePixelWidth = FileCoverMaxPixelSize;
        }
        else
        {
            image.DecodePixelHeight = FileCoverMaxPixelSize;
        }
    }

    private void MarkCurrentDocumentCoverDirty()
    {
        currentDocumentCoverNeedsRefresh = currentDocumentPath is not null;
    }

    private void InvalidateCurrentDocumentCoverIfNeeded()
    {
        if (!currentDocumentCoverNeedsRefresh || currentDocumentPath is null)
        {
            return;
        }

        SidebarDocumentItem? document = ViewModel.RecentDocuments.FirstOrDefault(
            item => string.Equals(
                item.Path,
                currentDocumentPath,
                StringComparison.OrdinalIgnoreCase));
        document?.RefreshAfterSave(invalidateCover: true);
        currentDocumentCoverNeedsRefresh = false;
    }
}
