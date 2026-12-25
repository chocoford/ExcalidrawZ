using ExcalidrawZ.App.ViewModels;
using ExcalidrawZ.Canvas.Bridge;
using ExcalidrawZ.Canvas.Synchronization;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Storage.Documents;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Text.Json;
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
        long Revision,
        string? DiskKey = null,
        string? DiskVersion = null);

    internal sealed record FileCoverImage(BitmapImage Image, byte[] Png);

    private readonly FileCoverDiskCache fileCoverDiskCache = new(Path.Combine(AppProfile.DataRoot, "cache", "file-covers", "v1"));
    private readonly Queue<FileCoverRequest> pendingFileCovers = new();
    private readonly HashSet<string> queuedFileCoverPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim sidebarLockProbes = new(2, 2);
    private FileCoverRequest? activeFileCover;
    private CancellationTokenSource? activeFileCoverCancellation;
    private bool isPreparingFileCover;
    private bool currentDocumentCoverNeedsRefresh;
    private int fileCoverGeneration;

    private async Task<BitmapImage?> CacheCurrentFileViewportAsync()
    {
        CanvasSession session = activeCanvasSession;
        if (isDisposed || currentPage != MainPage.Canvas || !session.IsReady || session.PendingLoad is not null ||
            securityLockedDocumentPath is not null) return null;

        string? path = session.DocumentPath;
        DocumentSaveTarget? target = session.Sync.CaptureSaveTarget(path);
        CollaborationRoomItem? room = session.Room;
        var deletedDrawing = session.DeletedDrawing;
        string? contextId = room is null ? deletedDrawing is null ? target?.FileId : session.Sync.LoadedFileId
            : session.Sync.LoadedFileId ?? $"room:{room.RoomId}";
        SidebarDocumentItem? document = deletedDrawing?.Document ?? room?.PreviewDocument ?? ViewModel.RecentDocuments.FirstOrDefault(
            item => string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase));
        if (contextId is null || document is null || document.CoverAccess == FileCoverAccess.Locked) return null;

        if (room is null) currentDocumentCoverNeedsRefresh = false;
        var request = new FileCoverRequest(document, document.Path, GetEffectiveTheme(), fileCoverGeneration, document.InvalidateCover());
        long roomRevision = session.PreviewRevision;
        string? diskVersion = room is null
            ? (session.Sync.IsDirty ? null : session.DiskVersion)
            : (session.PreviewDirty ? null : session.PreviewDiskVersion);
        try
        {
            FileCoverImage? cover = await RequestCurrentFileViewportAsync(session.Host.Client, contextId,
                request.Theme, securityAccessCancellation.Token);
            if (cover is null || !IsFileCoverCurrent(request) ||
                (deletedDrawing is not null && (session.DeletedDrawing != deletedDrawing || session.Sync.LoadedFileId != contextId)) ||
                (target is not null && !session.Sync.CanPersist(target)) ||
                roomRevision != session.PreviewRevision || request.Theme != GetEffectiveTheme() ||
                !document.TrySetCover(cover.Image, request.Theme, request.Revision, supersedePendingRenders: true)) return null;

            if (diskVersion is not null && !session.Sync.IsDirty && document.CoverAccess == FileCoverAccess.Plaintext &&
                GetFileCoverDiskKey(request.Path) is { } diskKey)
                _ = fileCoverDiskCache.StoreAsync(diskKey, request.Path, request.Theme, diskVersion, cover.Png, replacesViewport: true);

            return cover.Image;
        }
        catch (Exception exception)
        {
            System.Diagnostics.Debug.WriteLine($"Live file cover unavailable: {exception.Message}");
            return null;
        }
    }

    internal static async Task<FileCoverImage?> RequestCurrentFileViewportAsync(CanvasClient client,
        string contextId, string theme, CancellationToken token)
    {
        var message = BridgeMessage.Create(BridgeEvents.RequestPreview, new
        {
            contextId, theme, maxViewportEdge = FileCoverMaxPixelSize,
        });
        var result = await client.RequestAsync(message, BridgeEvents.DocumentPreview, BridgeRequestTimeout, token);
        return result.GetProperty("contextId").GetString() == contextId ? await DecodeFileCoverAsync(result) : null;
    }

    private void QueueMissingFileCovers(bool resetForTheme = false)
    {
        if (resetForTheme)
        {
            fileCoverGeneration++;
            CancelActiveFileCover();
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
            if (document.IsCloudPlaceholder || IsEditingFileCover(document.Path) || document.HasCurrentLockedCover || document.CoverTheme == theme ||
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

    // The editor exports its current viewport when it leaves. A saved-scene render would duplicate that work.
    private bool IsEditingFileCover(string path) => currentPage == MainPage.Canvas && activeFileOpenTransition is null &&
        string.Equals(currentCollaborationRoom?.PreviewDocument?.Path ?? currentDocumentPath, path, StringComparison.OrdinalIgnoreCase);

    private void TryStartNextFileCover()
    {
        if (isDisposed ||
            activeFileCover is not null ||
            isPreparingFileCover || pendingFileCovers.Count == 0)
        {
            return;
        }

        _ = StartNextFileCoverAsync();
    }

    private async Task StartNextFileCoverAsync()
    {
        isPreparingFileCover = true;
        List<FileCoverRequest> waitingForCanvas = [];
        try
        {
            while (pendingFileCovers.TryDequeue(out FileCoverRequest? request))
            {
                queuedFileCoverPaths.Remove(request.Path);
                SidebarDocumentItem? currentDocument = CoverDocuments.FirstOrDefault(
                    document => string.Equals(document.Path, request.Path, StringComparison.OrdinalIgnoreCase));
                if (request.Generation != fileCoverGeneration || IsEditingFileCover(request.Path) ||
                    currentDocument is null || currentDocument.HasCurrentLockedCover || currentDocument.CoverTheme == request.Theme)
                {
                    continue;
                }

                request = request with { Document = currentDocument, Revision = currentDocument.CoverRevision, DiskKey = null, DiskVersion = null };
                string source = GetCoverSourcePath(request.Document);
                try
                {
                    string? diskKey = string.Equals(source, request.Path, StringComparison.OrdinalIgnoreCase) &&
                        !trashPage.CoverDocuments.Contains(request.Document) ? GetFileCoverDiskKey(source) : null;
                    if (!CanGenerateFileCovers && (diskKey is null || !fileCoverDiskCache.HasEntry(diskKey, request.Theme)))
                    {
                        waitingForCanvas.Add(request);
                        continue;
                    }

                    DocumentFileContent content = await documentStore.ReadAsync(source);
                    if (!IsFileCoverCurrent(request)) continue;
                    bool isProtected = content.ProtectionId is not null;
                    request.Document.SetCoverAccess(isProtected ? FileCoverAccess.TemporarilyUnlocked : FileCoverAccess.Plaintext);
                    if (isProtected) _ = RemoveProtectedFileCoverAsync(source);
                    if (!isProtected && diskKey is not null)
                    {
                        request = request with { DiskKey = diskKey, DiskVersion = content.Version };
                        if (await fileCoverDiskCache.LoadAsync(diskKey, request.Theme, content.Version) is { } png)
                        {
                            if (!IsFileCoverCurrent(request)) continue;
                            BitmapImage? cachedImage = await TryDecodeCachedFileCoverAsync(png);
                            if (!IsFileCoverCurrent(request)) continue;
                            if (cachedImage is not null && TryPublishFileCover(request, cachedImage)) continue;
                        }
                    }
                    if (!IsFileCoverCurrent(request) || IsEditingFileCover(request.Path)) continue;
                    if (!CanGenerateFileCovers)
                    {
                        waitingForCanvas.Add(request);
                        continue;
                    }
                    ExcalidrawDocument document = ExcalidrawDocument.Parse(System.Text.Encoding.UTF8.GetString(content.Content));
                    try { await RenderQueuedFileCoverAsync(request, document.Root); }
                    catch (OperationCanceledException) when (IsFileCoverCurrent(request))
                    {
                        waitingForCanvas.Add(request);
                    }
                }
                catch (Exception error) when (error is LockedDocumentException ||
                    error is InvalidDataException && documentStore.IsKnownProtected(source))
                {
                    if (IsFileCoverCurrent(request)) request.Document.SetCoverAccess(FileCoverAccess.Locked);
                    _ = RemoveProtectedFileCoverAsync(source);
                }
                catch (Exception)
                {
                    // A malformed or unavailable file should not block the remaining previews.
                }
            }
        }
        finally
        {
            foreach (FileCoverRequest request in waitingForCanvas)
                if (IsFileCoverCurrent(request) && queuedFileCoverPaths.Add(request.Path)) pendingFileCovers.Enqueue(request);
            isPreparingFileCover = false;
            if (CanGenerateFileCovers) TryStartNextFileCover();
        }
    }

    private void SetFileCoverAccess(string path, FileCoverAccess access)
    {
        foreach (var document in CoverDocuments.Where(document => document.Path.Equals(path, StringComparison.OrdinalIgnoreCase)))
            document.SetCoverAccess(access);
        if (access != FileCoverAccess.Plaintext) _ = RemoveProtectedFileCoverAsync(path);
    }

    private string? GetFileCoverDiskKey(string path)
    {
        if (!libraryCatalog.Contains(path)) return $"path:{Path.GetFullPath(path).ToUpperInvariant()}";
        // Managed drawings keep their identity across moves so locking can purge earlier covers.
        return libraryCatalog.IsInitialized && libraryCatalog.Find(path) is { } item ? $"library:{item.Id:N}" : null;
    }

    private async Task RemoveProtectedFileCoverAsync(string path)
    {
        try
        {
            if (GetFileCoverDiskKey(path) is { } key) await fileCoverDiskCache.RemoveAsync(key);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine($"Could not remove protected drawing cover: {error.Message}");
        }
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
            if (access != FileCoverAccess.Plaintext) _ = RemoveProtectedFileCoverAsync(path);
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
            {
                document.SetCoverAccess(FileCoverAccess.Locked);
                _ = RemoveProtectedFileCoverAsync(source);
            }
        }
    }

    private async Task RenderQueuedFileCoverAsync(FileCoverRequest request, JsonElement document)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(securityAccessCancellation.Token);
        activeFileCover = request;
        activeFileCoverCancellation = cancellation;
        try
        {
            FileCoverImage? cover = await RenderSavedScenePreviewAsync(canvasHost!.Client, document, request.Theme,
                fitToElements: false, FileCoverMaxPixelSize, thumbnailViewport: true, BridgeRequestTimeout, cancellation.Token);
            if (cover is not null && TryPublishFileCover(request, cover.Image) &&
                request.Document.CoverAccess == FileCoverAccess.Plaintext &&
                request.DiskKey is { } diskKey && request.DiskVersion is { } version)
                _ = fileCoverDiskCache.StoreAsync(diskKey, request.Path, request.Theme, version, cover.Png);
        }
        finally
        {
            activeFileCover = null;
            activeFileCoverCancellation = null;
        }
    }

    private async Task<BitmapImage> CreateCanvasDocumentPreviewAsync(JsonElement document, string theme, bool fitToElements,
        int decodeWidth, CancellationToken token, bool thumbnailViewport = false)
    {
        token.ThrowIfCancellationRequested();
        if (isDisposed || canvasHost is null || !ViewModel.IsCanvasReady)
            throw new InvalidOperationException(AppText.Get("TheCanvasPreviewRendererIs_98488a5"));
        var preview = await RenderSavedScenePreviewAsync(canvasHost.Client, document, theme, fitToElements,
            decodeWidth, thumbnailViewport, TimeSpan.FromSeconds(20), token);
        return preview?.Image ?? throw new IOException(AppText.Get("PreviewUnavailable_b99fa6c"));
    }

    private static async Task<FileCoverImage?> RenderSavedScenePreviewAsync(CanvasClient client, JsonElement document,
        string theme, bool fitToElements, int decodeSize, bool thumbnailViewport, TimeSpan timeout, CancellationToken token)
    {
        var message = BridgeMessage.Create(BridgeEvents.RequestPreview, new
        {
            document, theme, fitToElements, maxViewportEdge = thumbnailViewport ? (int?)decodeSize : null,
        });
        var payload = await client.RequestAsync(message, BridgeEvents.DocumentPreview, timeout, token);
        var cover = await DecodeFileCoverAsync(payload, decodeSize, limitLongestEdge: thumbnailViewport);
        token.ThrowIfCancellationRequested();
        return cover;
    }

    private bool TryPublishFileCover(FileCoverRequest request, BitmapImage image)
    {
        if (!IsFileCoverCurrent(request) || !request.Document.TrySetCover(image, request.Theme, request.Revision)) return false;
        if (activeFileOpenTransition is { } transition &&
            IsCurrentFileOpenTransition(transition) && transition.OpenGeneration == documentOpenRequestGeneration &&
            string.Equals(transition.FileId, request.Document.Path, StringComparison.OrdinalIgnoreCase))
        {
            // The transition may have started with the retained older cover.
            SetFileOpenCoverDisplay(image, locked: false);
        }
        return true;
    }

    internal static async Task<BitmapImage?> TryDecodeCachedFileCoverAsync(byte[] png)
    {
        try { return await DecodeFileCoverAsync(png); }
        catch (Exception) { return null; }
    }

    private static async Task<FileCoverImage?> DecodeFileCoverAsync(JsonElement payload,
        int decodeSize = FileCoverMaxPixelSize, bool limitLongestEdge = true)
    {
        string? blobData = payload.TryGetProperty("blobData", out var data) ? data.GetString() : null;
        if (string.IsNullOrWhiteSpace(blobData)) return null;
        byte[] png = Convert.FromBase64String(blobData);
        return new(await DecodeFileCoverAsync(png, payload, decodeSize, limitLongestEdge), png);
    }

    private static async Task<BitmapImage> DecodeFileCoverAsync(byte[] png, JsonElement? payload = null,
        int decodeSize = FileCoverMaxPixelSize, bool limitLongestEdge = true)
    {
        using InMemoryRandomAccessStream stream = new();
        using (DataWriter writer = new(stream.GetOutputStreamAt(0)))
        {
            writer.WriteBytes(png);
            await writer.StoreAsync();
            writer.DetachStream();
        }
        stream.Seek(0);
        BitmapImage image = new();
        if (!limitLongestEdge) image.DecodePixelWidth = decodeSize;
        else if (payload is { } dimensions) ConfigureCoverDecodeSize(image, dimensions, decodeSize);
        await image.SetSourceAsync(stream);
        return image;
    }

    private void CancelActiveFileCover() => activeFileCoverCancellation?.Cancel();

    private bool IsFileCoverCurrent(FileCoverRequest request) => !isDisposed &&
        request.Path == request.Document.Path &&
        request.Generation == fileCoverGeneration && request.Revision == request.Document.CoverRevision &&
        CoverDocuments.Contains(request.Document);

    private static void ConfigureCoverDecodeSize(BitmapImage image, System.Text.Json.JsonElement payload, int maxPixelSize = FileCoverMaxPixelSize)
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

        if (Math.Max(width, height) <= maxPixelSize)
        {
            return;
        }

        if (width >= height)
        {
            image.DecodePixelWidth = maxPixelSize;
        }
        else
        {
            image.DecodePixelHeight = maxPixelSize;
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
