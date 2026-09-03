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
        int Generation);

    private readonly Queue<FileCoverRequest> pendingFileCovers = new();
    private readonly HashSet<string> queuedFileCoverPaths = new(StringComparer.OrdinalIgnoreCase);
    private FileCoverRequest? activeFileCover;
    private string? activeFileCoverCorrelationId;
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
                activeFileCover.Generation == fileCoverGeneration &&
                string.Equals(activeFileCover.Theme, theme, StringComparison.Ordinal) &&
                string.Equals(
                    activeFileCover.Document.Path,
                    document.Path,
                    StringComparison.OrdinalIgnoreCase);
            if (document.CoverTheme == theme ||
                isActiveRequest ||
                !queuedFileCoverPaths.Add(document.Path))
            {
                continue;
            }

            pendingFileCovers.Enqueue(new FileCoverRequest(
                document,
                theme,
                fileCoverGeneration));
        }

        TryStartNextFileCover();
    }

    private void TryStartNextFileCover()
    {
        if (canvasHost is null ||
            !ViewModel.IsCanvasReady ||
            currentPage == MainPage.Canvas ||
            pendingDocumentLoad is not null ||
            pendingDocumentSnapshot is not null ||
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
                if (request.Generation != fileCoverGeneration ||
                    request.Document.CoverTheme == request.Theme)
                {
                    continue;
                }

                try
                {
                    string json = await File.ReadAllTextAsync(request.Document.Path);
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
                    canvasHost?.Send(message);
                    return;
                }
                catch (Exception)
                {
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
                request.Generation != fileCoverGeneration ||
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
            request.Document.SetCover(image, request.Theme);
        }
        catch (Exception)
        {
            // Keep the neutral placeholder when a preview cannot be decoded.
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
        activeFileCover = null;
        activeFileCoverCorrelationId = null;
    }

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
