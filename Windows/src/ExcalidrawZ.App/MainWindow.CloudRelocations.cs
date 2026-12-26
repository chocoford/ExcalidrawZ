using ExcalidrawZ.App.ViewModels;
using ExcalidrawZ.Storage.Cloud;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private async Task RenameCloudFolderAsync(SidebarLinkedFolderItem folder)
    {
        string? name = await ShowNameDialogAsync(AppText.Get("RenameFolder_7249f19"), AppText.Get("FolderName_14d34ed"), folder.DisplayName, AppText.Get("Rename_3064d79"));
        if (name is null || name == folder.DisplayName || isDisposed) return;
        var session = CloudSessionForPath(folder.Path) ?? throw new IOException(AppText.Get("ReconnectCloudStorageBeforeRenaming_25a29b8"));
        await documentTransitionGate.WaitAsync(session.Cancellation.Token);
        try
        {
            if (isDisposed || !ReferenceEquals(CloudSessionForPath(folder.Path), session)) return;
            EnsureGroupNameAvailable(Path.GetDirectoryName(folder.Path)!, name, folder.Path);
            if (CurrentDocumentRelativeTo(folder.Path) is not null && !await FlushCurrentDocumentAsync()) return;
            if (!await FlushPresentationSettingsAsync()) return;

            await documentSaveGate.WaitAsync(session.Cancellation.Token);
            CloudCacheRelocation relocation;
            try
            {
                string destination = await session.Synchronizer.RenameLocalFolderAsync(folder.Path, name, session.Cancellation.Token);
                relocation = new(folder.Path, destination, IsFolder: true);
                await ApplyCloudCacheRelocationAsync(relocation);
            }
            finally { documentSaveGate.Release(); }

            await RefreshCloudCacheIndexAsync(session, new(0, 0, 0, [], FoldersChanged: true, Relocations: [relocation]));
            session.NextAttempt = DateTimeOffset.MinValue;
            QueueCloudUpload(relocation.Destination, isFolder: true);
            ViewModel.StatusText = AppText.Format("RenamedFolderTo_0ea1af9", Path.GetFileName(relocation.Destination));
        }
        finally { documentTransitionGate.Release(); }
    }

    private Task OnCloudCacheRelocatedAsync(CloudCacheRelocation relocation)
    {
        if (DispatcherQueue.HasThreadAccess) return ApplyCloudCacheRelocationAsync(relocation);
        TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!DispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                await ApplyCloudCacheRelocationAsync(relocation);
                completion.TrySetResult();
            }
            catch (Exception exception) { completion.TrySetException(exception); }
        })) completion.TrySetResult();
        return completion.Task;
    }

    private async Task ApplyCloudCacheRelocationAsync(CloudCacheRelocation relocation)
    {
        if (isDisposed) return;
        RelocateAutomationFileAccess(relocation.Source, relocation.Destination);
        bool movedCurrentDrawing = false;
        if (currentDocumentPath is { } current && relocation.DestinationFor(current) is { } destination && current != destination)
        {
            if (securityLockedDocumentPath is not null)
            {
                securityLockedDocumentPath = currentDocumentPath = destination;
                ViewModel.DocumentName = Path.GetFileNameWithoutExtension(destination);
            }
            else RelocateRetainedDocument(current, destination);
            movedCurrentDrawing = true;
        }

        foreach (SidebarDocumentItem document in ViewModel.RecentDocuments)
        {
            if (relocation.DestinationFor(document.Path) is not { } path || document.Path == path) continue;
            document.UpdateLibraryLocation(path, Path.GetFileNameWithoutExtension(path), document.LibraryId);
            document.SetDisplayLocation(GetDocumentDisplayLocation(path));
        }
        ViewModel.SearchDocuments(HomeSearchBox.Text);
        if (!isTemporaryFileHome)
        {
            activeGroupPath = relocation.DestinationFor(activeGroupPath) ?? activeGroupPath;
            if (movedCurrentDrawing && currentPage == MainPage.Canvas)
                activeGroupPath = Path.GetDirectoryName(currentDocumentPath!) ?? activeGroupPath;
        }

        if (relocation.IsFolder)
            preferencesService.TransferFileRanksUnder(relocation.Source, relocation.Destination);
        else
            preferencesService.TransferFileRank(relocation.Source, relocation.Destination, append: false);
        try
        {
            await fileHistoryStore.RelocateAsync(relocation.Source, relocation.Destination);
            await presentationStore.RelocateAsync(relocation.Source, relocation.Destination);
            editedPresentationConfigurations.Clear();
        }
        catch (IOException exception) { ViewModel.StatusText = AppText.Format("TheItemMovedButIts_35e387a", exception.Message); }
        if (movedCurrentDrawing)
        {
            QueueFileHistoryRefresh();
            InvalidatePresentation(delayed: true);
            if (documentSyncSession.IsDirty) ScheduleDocumentAutosave();
        }
    }
}
