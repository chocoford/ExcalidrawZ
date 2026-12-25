using ExcalidrawZ.App.ViewModels;
using ExcalidrawZ.App.Views;
using ExcalidrawZ.Canvas.Synchronization;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Storage.Documents;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private async void OpenButton_Click(object sender, RoutedEventArgs e) => await PickAndOpenDocumentAsync();

    private async Task PickAndOpenDocumentAsync()
    {
        try
        {
            FileOpenPicker picker = new()
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                ViewMode = PickerViewMode.List,
            };
            picker.FileTypeFilter.Add(".excalidraw");
            picker.FileTypeFilter.Add(".json");
            picker.FileTypeFilter.Add(".excalidrawlib");
            picker.FileTypeFilter.Add(".png");
            picker.FileTypeFilter.Add(".svg");

            nint windowHandle = WinRT.Interop.WindowNative.GetWindowHandle(this);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, windowHandle);

            StorageFile? file = await picker.PickSingleFileAsync();
            if (file is null)
            {
                return;
            }

            OpenExternalFiles([file.Path]);
        }
        catch (Exception exception)
        {
            ViewModel.StatusText = AppText.Format("OpenFailed_e86bd5f", exception.Message);
            await ShowErrorDialogAsync(AppText.Get("CouldnTOpenTheDrawing_6505004"), exception.Message);
        }
    }

    private async void FileHomeItemView_Invoked(object? sender, EventArgs e)
    {
        if (sender is FileHomeItemView
            {
                Document: SidebarDocumentItem document,
            } itemView)
        {
            await OpenDocumentFromItemAsync(document, itemView.TransitionSource);
        }
    }

    private async Task<bool> OpenDocumentFromItemAsync(
        SidebarDocumentItem document,
        FrameworkElement? transitionSource = null,
        LibraryTrashCard? deletedDrawing = null)
    {
        if (isDisposed) return false;
        try
        {
            await OpenDocumentAsync(document.Path, transitionSource, deletedDrawing: deletedDrawing);
            return true;
        }
        catch (Exception exception)
        {
            if (!isDisposed)
            {
                ViewModel.StatusText = AppText.Format("OpenFailed_e86bd5f", exception.Message);
                await ShowErrorDialogAsync(AppText.Get("CouldnTOpenTheDrawing_6505004"), exception.Message);
            }
            return false;
        }
    }

    private async void NewFileButton_Click(object sender, RoutedEventArgs e)
    {
        await CreateNewFileAsync();
    }

    private async void NewFileSplitButton_Click(SplitButton sender, SplitButtonClickEventArgs args)
    {
        await CreateNewFileAsync();
    }

    private async void NewFileKeyboardAccelerator_Invoked(
        KeyboardAccelerator sender,
        KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        await CreateNewFileAsync();
    }

    private async Task CreateNewFileAsync()
    {
        if (isDisposed || isCreatingDocument || isSavingDrawingDeparture || isApplyingCloudRefresh || !CanCreateDrawingHere)
        {
            return;
        }

        bool fromFileHome = currentPage == MainPage.FileHome && !isTemporaryFileHome;
        string destinationGroup = isTemporaryFileHome ? defaultGroupPath : activeGroupPath;
        long navigation = linkedFolderNavigationGeneration;
        long openIntent = documentOpenIntentGeneration;
        bool IsCurrentCreation() => !isDisposed && !isClosingAfterFlush && navigation == linkedFolderNavigationGeneration &&
            openIntent == documentOpenIntentGeneration && (!fromFileHome || currentPage == MainPage.FileHome && !isTemporaryFileHome &&
                string.Equals(activeGroupPath, destinationGroup, StringComparison.OrdinalIgnoreCase));

        isCreatingDocument = true;
        if (fromFileHome) SetFileHomeCreationProgress(true);
        try
        {
            if (!await FlushBeforeLeavingDrawingAsync() || !IsCurrentCreation())
            {
                return;
            }
            InvalidateCurrentDocumentCoverIfNeeded();

            ViewModel.StatusText = AppText.Get("CreatingNewFile_32827d3");
            _ = GetWorkspaceForPath(destinationGroup);
            CreatedLibraryDocument created = await defaultLibraryDocuments.CreateAsync(
                destinationGroup,
                initialAppState: preferencesService.Preferences.CreateInitialAppState());
            if (isDisposed) return;
            await RefreshLinkedDocumentFolderAsync(created.Path);
            if (isDisposed) return;

            AddOrPromoteRecentDocument(created.Path);
            FrameworkElement? source = null;
            if (fromFileHome && localCanvasSession.IsReady && IsCurrentCreation())
            {
                SetActiveGroup(destinationGroup);
                source = await PrepareNewFileCardAsync(created.Path);
            }
            if (!IsCurrentCreation())
            {
                // The drawing was saved, but a newer navigation owns the editor.
                if (!isDisposed && !isClosingAfterFlush) RefreshRecentDocumentNavigationItems();
                return;
            }

            if (localCanvasSession.IsReady)
            {
                await OpenDocumentAsync(created.Path, source);
                if (currentPage == MainPage.Canvas && string.Equals(currentDocumentPath, created.Path, StringComparison.OrdinalIgnoreCase))
                    ViewModel.StatusText = AppText.Get("NewFile");
            }
            else
            {
                startupDocumentPath = created.Path;
                currentDocumentPath = created.Path;
                ViewModel.DocumentName = created.DisplayName;
                RefreshRecentDocumentNavigationItems();
                ViewModel.IsDirty = false;
                ViewModel.StatusText = AppText.Get("PreparingCanvas_9fd535c");
                UpdateEmptyStates();
                ShowPage(MainPage.Canvas);
            }
        }
        catch (Exception exception)
        {
            if (!isDisposed) ViewModel.StatusText = AppText.Format("NewFileFailed_cba3682", exception.Message);
        }
        finally
        {
            isCreatingDocument = false;
            if (fromFileHome && !isDisposed) SetFileHomeCreationProgress(false);
        }
    }

    private void SetFileHomeCreationProgress(bool active)
    {
        FileHomeNewFileButton.IsEnabled = !active;
        FileHomeNewFileIcon.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
        FileHomeNewFileProgress.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        FileHomeNewFileProgress.IsActive = active;
    }

    private async void NewFolderButton_Click(object sender, RoutedEventArgs e)
    {
        await ShowCreateGroupDialogAsync(activeGroupPath);
    }

    private async void LinkLocalFolderMenuItem_Click(object sender, RoutedEventArgs e)
    {
        await LinkLocalFolderAsync();
    }

    private async Task LinkLocalFolderAsync()
    {
        try
        {
            FolderPicker picker = new()
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            };
            picker.FileTypeFilter.Add("*");

            nint windowHandle = WinRT.Interop.WindowNative.GetWindowHandle(this);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, windowHandle);

            StorageFolder? folder = await picker.PickSingleFolderAsync();
            if (folder is not null)
            {
                AddLinkedFolderNavigationItem(folder.Name, folder.Path);
                if (!await SaveLinkedFolderCatalogAsync()) return;
                await OpenLinkedFolderAsync(folder.Path);
            }
        }
        catch (Exception exception)
        {
            ViewModel.StatusText = AppText.Format("LinkFolderFailed_4a29e77", exception.Message);
        }
    }

    private async Task OpenDocumentAsync(
        string path,
        FrameworkElement? transitionSource = null, bool forceReload = false, bool backgroundCloudRefresh = false,
        bool ownsCloudRefreshTransition = false, LibraryTrashCard? deletedDrawing = null)
    {
        if (isDisposed || isSavingDrawingDeparture || isApplyingCloudRefresh && !ownsCloudRefreshTransition) return;
        string fullPath = Path.GetFullPath(path);
        if (!IsDrawingVisible(fullPath)) return;
        if (deletedDrawing is not null)
        {
            if (!ShowsMyFiles) return;
            fullPath = libraryCatalog.TrashContentPath(deletedDrawing.Item.Id);
        }
        else if (IsPathInside(fullPath, libraryCatalog.TrashPath)) return;
        string displayName = deletedDrawing?.Document.DisplayName ?? Path.GetFileNameWithoutExtension(fullPath);
        if (!backgroundCloudRefresh)
        {
            long intentGeneration = ++documentOpenIntentGeneration;
            long navigationAtIntent = linkedFolderNavigationGeneration;
            bool IsLatestIntent() => !isDisposed && intentGeneration == documentOpenIntentGeneration;
            bool IsCurrentDownload() => IsLatestIntent() && navigationAtIntent == linkedFolderNavigationGeneration;
            if (deletedDrawing is null)
            {
                await WaitForCloudDrawingAsync(fullPath, IsCurrentDownload);
                if (!IsCurrentDownload()) return;
                var review = await ReviewCloudConflictForPathAsync(fullPath, IsLatestIntent);
                if (!IsLatestIntent() || review == CloudConflictReview.Unresolved) return;
                if (review == CloudConflictReview.Resolved)
                {
                    if (!File.Exists(fullPath)) return;
                    forceReload = true;
                }
            }
        }
        forceReload |= administrationChangedDocuments.Remove(fullPath);
        long openGeneration = backgroundCloudRefresh ? documentOpenRequestGeneration : ++documentOpenRequestGeneration;
        if (!backgroundCloudRefresh) ++linkedFolderNavigationGeneration;
        long navigationGeneration = linkedFolderNavigationGeneration;
        bool IsCurrentRequest() => !isDisposed && openGeneration == documentOpenRequestGeneration &&
            (deletedDrawing is null || ShowsMyFiles) &&
            (!backgroundCloudRefresh || navigationGeneration == linkedFolderNavigationGeneration && currentPage == MainPage.Canvas);

        if (canvasHost is null || !localCanvasSession.IsReady)
        {
            if (backgroundCloudRefresh) return;
            if (canvasStartupFailed) throw new IOException(AppText.Get("TheCanvasCouldNotStart_ef35950"));
            startupDocumentPath = fullPath;
            ViewModel.DocumentName = displayName;
            ShowFileOpenCover(fullPath);
            ShowPage(MainPage.Canvas);
            return;
        }

        if (backgroundCloudRefresh)
        {
            if (!ownsCloudRefreshTransition && !await documentTransitionGate.WaitAsync(0)) return;
        }
        else
        {
            if (documentTransitionGate.CurrentCount == 0) ShowFileOpenCover(fullPath);
            await documentTransitionGate.WaitAsync();
        }
        MainPage sourcePage = currentPage;
        openingCloudEditorPath = deletedDrawing is null ? fullPath : null;
        FileOpenTransition? fileOpenTransition = null;
        bool fileLoadStarted = false;
        try
        {
            if (!IsCurrentRequest() || backgroundCloudRefresh && documentSyncSession.IsDirty) return;
            bool reuseLoadedDrawing = !forceReload && string.Equals(
                PresentedDrawingPath,
                fullPath,
                StringComparison.OrdinalIgnoreCase) &&
                string.Equals(
                    documentSyncSession.LoadedPath,
                fullPath,
                StringComparison.OrdinalIgnoreCase);
            if (reuseLoadedDrawing && sourcePage != MainPage.Canvas && !documentSyncSession.IsDirty && CloudSessionForPath(fullPath) is not null)
            {
                // Sync may have refreshed the local copy while its canvas was closed.
                try { reuseLoadedDrawing = (await DocumentFileAccess.ReadAsync(fullPath)).Version == currentDocumentDiskVersion; }
                catch (IOException exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
                { reuseLoadedDrawing = false; }
                if (!IsCurrentRequest()) return;
            }
            if (reuseLoadedDrawing)
            {
                if (sourcePage == MainPage.Canvas)
                {
                    if (activeFileOpenTransition is { } pending &&
                        string.Equals(pending.FileId, fullPath, StringComparison.OrdinalIgnoreCase))
                    {
                        ViewModel.DocumentName = currentCollaborationRoom?.Name ?? displayName;
                        fileOpenTransition = pending with { OpenGeneration = openGeneration };
                        activeFileOpenTransition = fileOpenTransition;
                        await CompleteFileOpenTransitionAsync(fileOpenTransition);
                    }
                    else if (FileOpenTransitionLayer.Visibility == Visibility.Visible)
                    {
                        CancelFileOpenTransition(activeFileOpenTransition);
                        UpdateSidebarSelection();
                    }
                    await RevealOpenedDocumentNavigationAsync(fullPath, openGeneration);
                    return;
                }
                ImageSource? existingCanvasPreview = await CaptureCurrentCanvasPreviewAsync();
                if (!IsCurrentRequest()) return;
                fileOpenTransition = PrepareFileOpenTransition(fullPath, transitionSource, existingCanvasPreview);
                ShowPage(MainPage.Canvas);
                StartFileOpenTransition(fileOpenTransition);
                await CompleteFileOpenTransitionAsync(fileOpenTransition);
                await RevealOpenedDocumentNavigationAsync(fullPath, openGeneration);
                return;
            }

            if (!backgroundCloudRefresh && !await FlushBeforeLeavingDrawingAsync() && IsCurrentRequest())
            {
                if (IsSaveTargetStillMissing(activeCanvasSession))
                {
                    ShowPage(sourcePage);
                    SelectActiveDocumentNavigationItem();
                    return;
                }
                throw new IOException(AppText.Get("TheCurrentDrawingCouldNot_4441509"));
            }
            if (!IsCurrentRequest()) return;
            if (deletedDrawing is not null && currentPage == MainPage.Canvas && !await PrepareCanvasExitAsync()) return;
            if (!IsCurrentRequest()) return;
            fileOpenTransition = PrepareFileOpenTransition(fullPath, transitionSource);
            ViewModel.StatusText = AppText.Format("Opening_17e2087", displayName);
            if (!backgroundCloudRefresh) ShowPage(MainPage.Canvas);
            StartFileOpenTransition(fileOpenTransition);
            if (!backgroundCloudRefresh && sourcePage == MainPage.Canvas &&
                (currentCollaborationRoom is not null || !string.Equals(currentDocumentPath, fullPath, StringComparison.OrdinalIgnoreCase)))
            {
                await CacheCurrentFileViewportAsync();
                if (!IsCurrentRequest()) return;
            }
            InvalidateCurrentDocumentCoverIfNeeded();

            bool isRoomBackingDocument = currentCollaborationRoom?.LocalDocumentPath is { } backingPath &&
                string.Equals(fullPath, backingPath, StringComparison.OrdinalIgnoreCase);
            if (canvasHost.IsCollaborationPage && !isRoomBackingDocument)
            {
                // Local files must never be loaded into a connected cloud room.
                startupDocumentPath = null;
                ActivateCanvasSession(localCanvasSession);
                CanvasWebView.IsHitTestVisible = false;
            }

            DocumentFileContent fileContent;
            try { fileContent = await documentStore.ReadAsync(fullPath); }
            catch (LockedDocumentException)
            {
                if (!IsCurrentRequest()) return;
                if (currentPage != MainPage.Canvas)
                {
                    CancelFileOpenTransition(fileOpenTransition);
                    return;
                }
                SetFileCoverAccess(fullPath, FileCoverAccess.Locked);
                if (IsCurrentFileOpenTransition(fileOpenTransition)) SetFileOpenCoverDisplay(null, locked: true);
                SelectActiveDocumentNavigationItem(reveal: true);
                long unlockNavigationGeneration = linkedFolderNavigationGeneration;
                // Background sync can expose a newly locked revision without initiating Windows Hello.
                var unlock = backgroundCloudRefresh
                    ? (Unlocked: false, Message: (string?)null)
                    : await TryUnlockDrawingAutomaticallyAsync(fullPath);
                if (!IsCurrentRequest()) return;
                if (currentPage != MainPage.Canvas || linkedFolderNavigationGeneration != unlockNavigationGeneration)
                {
                    CancelFileOpenTransition(fileOpenTransition);
                    UpdateSidebarSelection();
                    return;
                }
                if (!unlock.Unlocked)
                {
                    CancelFileOpenTransition(fileOpenTransition, restoreCanvas: false);
                    await ShowLockedDrawingAsync(fullPath, unlock.Message, deletedDrawing);
                    if (deletedDrawing is null)
                    {
                        AddOrPromoteRecentDocument(fullPath);
                        SetFileCoverAccess(fullPath, FileCoverAccess.Locked);
                        if (temporaryDocuments.Contains(fullPath)) { isTemporaryFileHome = true; TemporaryFilesHeader.IsExpanded = true; }
                        else SetActiveGroup(Path.GetDirectoryName(fullPath) ?? defaultGroupPath);
                        RefreshRecentDocumentNavigationItems();
                    }
                    await RevealOpenedDocumentNavigationAsync(fullPath, openGeneration);
                    return;
                }
                fileContent = await documentStore.ReadAsync(fullPath);
            }
            long? protectedAccess = IsProtectedDrawing(fullPath) ? documentStore.CaptureReadAccess(fullPath) : null;
            string json = System.Text.Encoding.UTF8.GetString(fileContent.Content)
                .TrimStart('\uFEFF');
            ExcalidrawDocument document = ExcalidrawDocument.Parse(json);
            if (!IsCurrentRequest() || backgroundCloudRefresh && documentSyncSession.IsDirty) return;
            fileLoadStarted = true;
            activeCanvasSession.DeletedDrawing = deletedDrawing;
            if (deletedDrawing is not null) currentDocumentPath = null;
            await LoadDocumentIntoCanvasAsync(fullPath, document);
            if (protectedAccess is { } access) documentStore.EnsureReadAccess(fullPath, access);

            currentDocumentPath = deletedDrawing is null ? fullPath : null;
            activeCanvasSession.SetDocumentBaseline(document, deletedDrawing is null ? fileContent.Version : null);
            activeCanvasSession.DocumentProtectionId = fileContent.ProtectionId;
            CompleteSecurityOpen();
            ResetFileHistorySession();
            ResetPresentationSession();
            RefreshCanvasDrawingSettingsFromDocument();
            ViewModel.IsDirty = false;
            // A queued newer open still needs this file's save identity, but must not reveal this intermediate scene.
            if (!IsCurrentRequest()) return;
            if (currentCollaborationRoom is null)
            {
                ViewModel.DocumentName = displayName;
                if (deletedDrawing is null) AddOrPromoteRecentDocument(fullPath);
                SetFileCoverAccess(fullPath, protectedAccess is not null ? FileCoverAccess.TemporarilyUnlocked : FileCoverAccess.Plaintext);
                if (deletedDrawing is null)
                {
                    if (temporaryDocuments.Contains(fullPath))
                    {
                        isTemporaryFileHome = true;
                        TemporaryFilesHeader.IsExpanded = true;
                    }
                    else SetActiveGroup(Path.GetDirectoryName(fullPath) ?? defaultGroupPath);
                    QueueMissingFileCovers();
                    RefreshRecentDocumentNavigationItems();
                }
            }
            else
            {
                ViewModel.DocumentName = currentCollaborationRoom.Name;
            }
            ViewModel.StatusText = AppText.Get("DocumentOpened_0b14cdd");
            UpdateEmptyStates();
            if (!backgroundCloudRefresh) ShowPage(MainPage.Canvas);
            await CompleteFileOpenTransitionAsync(fileOpenTransition);
            if (!backgroundCloudRefresh) await RevealOpenedDocumentNavigationAsync(fullPath, openGeneration);
        }
        catch
        {
            if (IsCurrentRequest())
            {
                CancelFileOpenTransition(fileOpenTransition);
                if (!isDisposed)
                {
                    if (fileLoadStarted)
                    {
                        // A timed-out/failed renderer may already contain the target scene. Do not expose it
                        // under the old file's save identity. The previous drawing was flushed before loading.
                        ResetCurrentDocumentState();
                        CanvasWebView.Opacity = 0;
                        ShowPage(deletedDrawing is null ? MainPage.FileHome :
                            trashPage.Cards.Count == 0 ? MainPage.Home : MainPage.Trash);
                    }
                    else
                    {
                        if (PresentedDrawingPath is { } loadedPath)
                            ViewModel.DocumentName = currentCollaborationRoom?.Name ?? CurrentDeletedDrawing?.Document.DisplayName ??
                                Path.GetFileNameWithoutExtension(loadedPath);
                        ShowPage(sourcePage);
                    }
                    SelectActiveDocumentNavigationItem();
                }
            }
            throw;
        }
        finally
        {
            if (backgroundCloudRefresh && fileOpenTransition is not null && openGeneration == documentOpenRequestGeneration)
                CancelFileOpenTransition(fileOpenTransition);
            openingCloudEditorPath = null;
            if (!ownsCloudRefreshTransition) documentTransitionGate.Release();
        }
    }

    private void UpdateEmptyStates()
    {
        HomeRecentEmptyText.Visibility = ViewModel.VisibleRecentDocuments.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        FileHomeFoldersGrid.Visibility = ViewModel.GroupFolders.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        FileHomeEmptyState.Visibility = ViewModel.GroupDocuments.Count == 0 && ViewModel.GroupFolders.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void LoadDefaultLibraryDocuments()
    {
        try
        {
            // A staged key rotation may replace the catalog itself. Do not reconcile/change
            // its file hash before RootGrid_Loaded resumes that journal.
            if (File.Exists(Path.Combine(SecurityDirectory, "key-migration", "migration.json"))) return;
            if (libraryCatalog.IsInitialized) libraryCatalog.Reconcile();
            else libraryCatalog.Initialize(preferencesService.Preferences.DefaultGroupName, preferencesService.Preferences.FileRanks);
            // Complete one-time metadata imports before any rename, deletion or path reuse is possible.
            _ = fileHistoryStore.LoadAsync(defaultGroupPath).GetAwaiter().GetResult();
            _ = presentationStore.LoadAsync(ExcalidrawZ.Storage.Presentation.PresentationConfigurationStore.FileKey(defaultGroupPath)).GetAwaiter().GetResult();
            foreach (var document in ViewModel.RecentDocuments.Where(document => libraryCatalog.Contains(document.Path) &&
                libraryCatalog.Find(document.Path)?.State != LibraryItemState.Active).ToArray())
                ViewModel.RemoveRecentDocument(document.Path);
            foreach (var file in libraryCatalog.AllItems().Where(item => item.Kind == LibraryItemKind.File).OrderBy(item => item.UpdatedAt))
                AddOrPromoteRecentDocument(file.Path);

            RefreshRecentDocumentNavigationItems();
            UpdateEmptyStates();
        }
        catch (Exception exception)
        {
            ViewModel.StatusText = AppText.Format("LibraryLoadFailed_ae9320a", exception.Message);
        }
    }

    private void SetActiveGroup(string groupPath)
    {
        bool wasTemporaryFileHome = isTemporaryFileHome;
        isTemporaryFileHome = false;
        TemporaryFileHomeMoreButton.Visibility = Visibility.Collapsed;
        TemporaryFileHomeCommandBar.Visibility = Visibility.Collapsed;
        string fullPath = Path.GetFullPath(groupPath);
        if (!Directory.Exists(fullPath) || (!libraryWorkspace.IsInLibrary(fullPath) && FindLinkedFolderRoot(fullPath) is null))
        {
            fullPath = defaultGroupPath;
        }

        if (wasTemporaryFileHome || !string.Equals(activeGroupPath, fullPath, StringComparison.OrdinalIgnoreCase))
            FileHomeDocumentsGrid.SelectedItems.Clear();
        activeGroupPath = fullPath;
        UpdateDrawingCreationVisibility();
        UpdateFileHomeBreadcrumb();
        ViewModel.SetGroupDocuments(SortGroupDocuments(
            ViewModel.RecentDocuments.Where(document => string.Equals(
                Path.GetDirectoryName(document.Path),
                activeGroupPath,
                StringComparison.OrdinalIgnoreCase))));
        UpdateFileHomeFolders(fullPath);
        UpdateEmptyStates();
        QueueCloudStatusRefresh();
    }

    private IEnumerable<SidebarDocumentItem> SortGroupDocuments(IEnumerable<SidebarDocumentItem> documents) =>
        DrawingFileOrder.Sort(documents, preferencesService.Preferences.FileSortField,
            document => document.DisplayName, document => document.ModifiedAtUtc,
            document => preferencesService.GetFileRank(document.Path));

    private void AddLinkedFolderNavigationItem(string displayName, string path)
    {
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        bool alreadyLinked = LinkedStorageHeader.MenuItems
            .OfType<NavigationViewItem>()
            .Select(item => item.DataContext)
            .OfType<SidebarLinkedFolderItem>()
            .Any(item => string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase));
        if (alreadyLinked)
        {
            return;
        }

        SidebarLinkedFolderItem linkedFolder = new(displayName, path);
        NavigationViewItem navigationItem = CreateLinkedFolderNavigationItem(linkedFolder, isRoot: true);

        LinkedStorageHeader.MenuItems.Add(navigationItem);
        ApplyLinkedFolderOrder();
        linkedFolderNavigationItems[path] = navigationItem;
        LinkedStorageHeader.IsExpanded = true;
        UpdateLinkedStorageEmptyState();
        RefreshDocumentDisplayLocations();
    }

    private void UpdateLinkedStorageEmptyState()
    {
        bool hasLinkedStorage = LinkedStorageHeader.MenuItems
            .OfType<NavigationViewItem>()
            .Any(item => item.DataContext is SidebarLinkedFolderItem);
        LinkedStorageEmptyItem.Visibility =
            hasLinkedStorage || isLinkedStoragePlaceholderDismissed
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private void DismissLinkedStoragePlaceholder_Click(
        object sender,
        RoutedEventArgs e)
    {
        isLinkedStoragePlaceholderDismissed = true;
        try
        {
            string? directory =
                Path.GetDirectoryName(linkedStoragePlaceholderDismissedPath);
            if (directory is not null)
            {
                Directory.CreateDirectory(directory);
                File.WriteAllText(linkedStoragePlaceholderDismissedPath, string.Empty);
            }
        }
        catch (IOException)
        {
            // Dismissing the optional suggestion should still work for the
            // current session if its preference cannot be persisted.
        }
        catch (UnauthorizedAccessException)
        {
            // Keep the UI responsive in restricted or portable environments.
        }
        UpdateLinkedStorageEmptyState();
    }

    private void AddOrPromoteRecentDocument(string path)
    {
        if (IsUnlinkedExternalDocument(path)) temporaryDocuments.Register(path);
        var file = libraryCatalog.IsInitialized && libraryCatalog.Contains(path) ? libraryCatalog.Find(path) ?? libraryCatalog.RegisterFile(path) : null;
        ViewModel.AddOrPromoteRecentDocument(path, GetDocumentDisplayLocation(path), file?.Id, file?.Name);
    }

    private void RefreshDocumentDisplayLocations()
    {
        foreach (SidebarDocumentItem document in ViewModel.RecentDocuments)
        {
            document.SetDisplayLocation(GetDocumentDisplayLocation(document.Path));
        }
    }

    private string GetDocumentDisplayLocation(string path)
    {
        if (temporaryDocuments.Contains(path))
            return $"{AppText.Get("Temporary_a29c13b")} · {Path.GetDirectoryName(Path.GetFullPath(path))}";
        string documentDirectory = Path.GetDirectoryName(Path.GetFullPath(path)) ?? string.Empty;
        string? libraryRoot = Directory.GetParent(defaultGroupPath)?.FullName;
        if (libraryRoot is not null && IsPathInside(documentDirectory, libraryRoot))
        {
            return LibraryGroupDisplayNames.Location(libraryRoot, documentDirectory, defaultGroupPath, GetGroupDisplayName(defaultGroupPath));
        }

        SidebarLinkedFolderItem? linkedFolder = LinkedStorageHeader.MenuItems
            .OfType<NavigationViewItem>()
            .Select(item => item.DataContext)
            .OfType<SidebarLinkedFolderItem>()
            .Where(item => IsPathInside(documentDirectory, item.Path))
            .OrderByDescending(item => Path.GetFullPath(item.Path).Length)
            .FirstOrDefault();
        if (linkedFolder is not null)
        {
            string relativeLocation = JoinDisplayPath(linkedFolder.Path, documentDirectory);
            return relativeLocation == "/"
                ? linkedFolder.DisplayName
                : $"{linkedFolder.DisplayName} / {relativeLocation}";
        }

        return Path.GetFileName(documentDirectory.TrimEnd(
            Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar)) is { Length: > 0 } folderName
            ? folderName
            : "/";
    }

    private static bool IsPathInside(string candidatePath, string rootPath)
    {
        string relativePath = Path.GetRelativePath(
            Path.GetFullPath(rootPath),
            Path.GetFullPath(candidatePath));
        return relativePath == "." ||
            (!Path.IsPathRooted(relativePath) &&
             relativePath != ".." &&
             !relativePath.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal) &&
             !relativePath.StartsWith($"..{Path.AltDirectorySeparatorChar}", StringComparison.Ordinal));
    }

    private static string JoinDisplayPath(string rootPath, string directoryPath)
    {
        string relativePath = Path.GetRelativePath(
            Path.GetFullPath(rootPath),
            Path.GetFullPath(directoryPath));
        if (relativePath == ".")
        {
            return "/";
        }

        return string.Join(
            " / ",
            relativePath.Split(
                [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                StringSplitOptions.RemoveEmptyEntries));
    }
}

internal sealed record SidebarLinkedFolderItem(string DisplayName, string Path);

internal sealed record SidebarGroupItem(string DisplayName, string Path, bool IsDefault, Guid? LibraryId = null);
