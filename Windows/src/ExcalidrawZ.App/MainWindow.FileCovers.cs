using ExcalidrawZ.App.ViewModels;
using ExcalidrawZ.Canvas.Bridge;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Storage.Documents;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private const int FileCoverMaxPixelSize = 720;

    private sealed record FileCoverRequest(
        SidebarDocumentItem Document,
        string Path,
        string Theme,
        int Generation,
        long Revision);

    private readonly Queue<FileCoverRequest> pendingFileCovers = new();
    private readonly HashSet<string> queuedFileCoverPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim sidebarLockProbes = new(2, 2);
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
        foreach (SidebarDocumentItem document in CoverDocuments)
        {
            bool isActiveRequest = activeFileCover is not null &&
                ReferenceEquals(activeFileCover.Document, document) &&
                activeFileCover.Path == document.Path &&
                activeFileCover.Generation == fileCoverGeneration &&
                activeFileCover.Revision == document.CoverRevision &&
                string.Equals(activeFileCover.Theme, theme, StringComparison.Ordinal);
            if (document.HasCurrentLockedCover || document.CoverTheme == theme ||
                isActiveRequest ||
                !queuedFileCoverPaths.Add(document.Path))
            {
                continue;
            }

            pendingFileCovers.Enqueue(new FileCoverRequest(
                document,
                document.Path,
                theme,
                fileCoverGeneration,
                document.CoverRevision));
        }

        TryStartNextFileCover();
    }

    private bool CanGenerateFileCovers => !isDisposed && canvasHost is not null &&
        // Preview export renders the supplied saved scene offscreen; it is safe while another file is visible.
        ViewModel.IsCanvasReady &&
        pendingDocumentLoad is null && activeCanvasSession.PendingSnapshot is null;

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
                queuedFileCoverPaths.Remove(request.Path);
                SidebarDocumentItem? currentDocument = CoverDocuments.FirstOrDefault(
                    document => string.Equals(document.Path, request.Path, StringComparison.OrdinalIgnoreCase));
                if (request.Generation != fileCoverGeneration ||
                    currentDocument is null || currentDocument.HasCurrentLockedCover || currentDocument.CoverTheme == request.Theme)
                {
                    continue;
                }

                request = request with { Document = currentDocument, Revision = currentDocument.CoverRevision };
                string source = GetCoverSourcePath(request.Document);
                try
                {
                    string json = System.Text.Encoding.UTF8.GetString((await documentStore.ReadAsync(source)).Content);
                    if (!IsFileCoverCurrent(request)) continue;
                    request.Document.SetCoverAccess(documentStore.IsKnownProtected(source) ? FileCoverAccess.TemporarilyUnlocked : FileCoverAccess.Plaintext);
                    if (!CanGenerateFileCovers)
                    {
                        if (queuedFileCoverPaths.Add(request.Path)) pendingFileCovers.Enqueue(request);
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
                catch (Exception error) when (error is LockedDocumentException ||
                    error is InvalidDataException && documentStore.IsKnownProtected(source))
                {
                    if (IsFileCoverCurrent(request)) request.Document.SetCoverAccess(FileCoverAccess.Locked);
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

    private void SetFileCoverAccess(string path, FileCoverAccess access)
    {
        foreach (var document in CoverDocuments.Where(document => document.Path.Equals(path, StringComparison.OrdinalIgnoreCase)))
            document.SetCoverAccess(access);
    }

    private async Task ProbeSidebarDrawingLockAsync(SidebarDocumentItem document)
    {
        if (isDisposed || document.CoverAccess != FileCoverAccess.Plaintext) return;
        string path = document.Path;
        long revision = document.CoverRevision;
        long accessGeneration = unlockGeneration;
        CancellationToken token = linkedFolderReads.Token;
        try
        {
            await sidebarLockProbes.WaitAsync(token);
            FileCoverAccess access;
            try
            {
                access = await Task.Run(async () =>
                {
                    byte[] bytes = await File.ReadAllBytesAsync(path, token).ConfigureAwait(false);
                    if (!LockedContentEnvelope.IsLocked(bytes)) return FileCoverAccess.Plaintext;
                    return documentStore.HasUnlockedContent && documentStore.IsUnlocked(path)
                        ? FileCoverAccess.TemporarilyUnlocked : FileCoverAccess.Locked;
                }, token);
            }
            finally { sidebarLockProbes.Release(); }

            if (!isDisposed && document.CoverRevision == revision && document.CoverAccess == FileCoverAccess.Plaintext &&
                string.Equals(document.Path, path, StringComparison.OrdinalIgnoreCase))
                document.SetCoverAccess(access == FileCoverAccess.TemporarilyUnlocked && accessGeneration != unlockGeneration
                    ? FileCoverAccess.Locked : access);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            // A file may move or become unavailable while its sidebar row is being realized.
        }
    }

    private void CoverLockedFilePreviews()
    {
        foreach (var document in CoverDocuments)
        {
            string source = GetCoverSourcePath(document);
            if (document.CoverAccess != FileCoverAccess.Plaintext || documentStore.IsKnownProtected(source) ||
                document.CoverImage is not null && IsProtectedDrawing(source))
                document.SetCoverAccess(FileCoverAccess.Locked);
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
                SetFileOpenCoverDisplay(image, locked: false);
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
        request.Path == request.Document.Path &&
        request.Generation == fileCoverGeneration && request.Revision == request.Document.CoverRevision &&
        CoverDocuments.Contains(request.Document);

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
