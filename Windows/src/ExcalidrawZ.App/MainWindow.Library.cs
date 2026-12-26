using System.Diagnostics;
using ExcalidrawZ.App.ViewModels;
using ExcalidrawZ.App.Views;
using ExcalidrawZ.Storage.Presentation;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Input;
using Windows.Storage;
using Windows.Storage.Pickers;
using FileSystem = Microsoft.VisualBasic.FileIO.FileSystem;
using RecycleOption = Microsoft.VisualBasic.FileIO.RecycleOption;
using UIOption = Microsoft.VisualBasic.FileIO.UIOption;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private void FileHomeItemView_ContextMenuRequested(object? sender, EventArgs e)
    {
        if (sender is FileHomeItemView
            {
                Document: SidebarDocumentItem document,
            } item)
        {
            CreateDocumentContextFlyout(document).ShowAt(item);
        }
    }

    private MenuFlyout CreateDocumentContextFlyout(SidebarDocumentItem document)
    {
        if (temporaryDocuments.Contains(document.Path)) return CreateTemporaryDocumentMenu(document);
        MenuFlyout flyout = new();
        flyout.Items.Add(MenuItem(AppText.Get("Open_ed077f3"), "\uE8A7", async () =>
            await OpenDocumentFromItemAsync(document)));
        if (document.IsCloudPlaceholder) return flyout;
        flyout.Items.Add(MenuItem(AppText.Get("Rename_3064d79"), "\uE70F", async () =>
            await RenameDocumentAsync(document)));
        flyout.Items.Add(MenuItem(AppText.Get("Duplicate_02cdaab"), "\uE8C8", async () =>
            await DuplicateDocumentAsync(document)));
        if (AppFeatureAvailability.ContentEncryption && libraryWorkspace.IsInLibrary(document.Path))
            flyout.Items.Add(MenuItem(AppText.Get("LockDrawing_74c89be"), "\uE72E", async () => await LockDrawingAsync(document.Path)));
        flyout.Items.Add(CreateAutomationFileAccessMenu(document));

        MenuFlyoutSubItem moveMenu = new()
        {
            Text = AppText.Get("MoveTo_beb8194"),
            Icon = new FontIcon { Glyph = "\uE8DE" },
        };
        if (ShowsMyFiles) AddGroupDestinations(moveMenu.Items, libraryRootPath, document);
        if (CloudSessionForPath(document.Path) is not null)
            moveMenu.Items.Insert(0, MenuItem(AppText.Get("WithinThisCloudFolder_3e055fb"), "\uE8B7", async () => await RunCloudActionAsync(() => MoveDrawingWithinCloudAsync(document))));
        moveMenu.IsEnabled = moveMenu.Items.Count > 0;
        flyout.Items.Add(moveMenu);

        if (!libraryWorkspace.IsInLibrary(document.Path))
        {
            flyout.Items.Add(new MenuFlyoutSeparator());
            flyout.Items.Add(MenuItem(AppText.Get("ShowInFileExplorer_b390c3c"), "\uE8B7", () =>
                RevealInFileExplorer(document.Path)));
        }
        flyout.Items.Add(new MenuFlyoutSeparator());
        var delete = MenuItem(AppText.Get("Delete_e2d0a54"), "\uE74D", async () => await DeleteDocumentAsync(document));
        delete.Foreground = (Brush)Application.Current.Resources["SystemFillColorCriticalBrush"];
        flyout.Items.Add(delete);
        return flyout;
    }

    private void FileHomeMoreButton_Click(object sender, RoutedEventArgs e)
    {
        if (currentPage != MainPage.FileHome || sender is not FrameworkElement target)
        {
            return;
        }

        if (isTemporaryFileHome) { CreateTemporaryGroupMenu(includeOpen: false).ShowAt(target); return; }

        string groupPath = Path.GetFullPath(activeGroupPath);
        bool isLibraryFolder = libraryWorkspace.IsInLibrary(groupPath);
        MenuFlyout flyout;
        if (!isLibraryFolder && FindLinkedFolderRoot(groupPath) is { } root)
        {
            var folder = string.Equals(groupPath, root.Path, StringComparison.OrdinalIgnoreCase)
                ? root : new SidebarLinkedFolderItem(Path.GetFileName(groupPath), groupPath);
            flyout = CreateLinkedFolderContextFlyout(folder, fromToolbar: true);
        }
        else
        {
            if (!isLibraryFolder || !Directory.Exists(groupPath))
            {
                SetActiveGroup(defaultGroupPath);
                groupPath = activeGroupPath;
            }
            flyout = CreateGroupContextFlyout(CreateSidebarGroup(groupPath), fromToolbar: true);
        }

        if (CanCreateDrawingHere)
        {
            MenuFlyoutItem fromClipboard = MenuAction(AppText.Get("NewFileFromClipboard_f94206f"), CreateFileFromClipboardAsync);
            fromClipboard.Icon = new FontIcon { Glyph = "\uE77F" };
            flyout.Items.Insert(0, fromClipboard);
        }
        flyout.ShowAt(target);
    }

    private MenuFlyout CreateGroupContextFlyout(
        SidebarGroupItem group,
        bool fromToolbar = false)
    {
        MenuFlyout flyout = new();
        if (!fromToolbar)
        {
            flyout.Items.Add(MenuItem(AppText.Get("Open_ed077f3"), "\uE8A7", () => OpenGroup(group.Path)));
            flyout.Items.Add(MenuItem(AppText.Get("NewFile"), "\uE70F", async () =>
            {
                SetActiveGroup(group.Path);
                await CreateNewFileAsync();
            }));
            flyout.Items.Add(MenuItem(AppText.Get("CreateSubgroup_6159318"), "\uE8F4", async () =>
                await ShowCreateGroupDialogAsync(group.Path)));
        }

        flyout.Items.Add(CreateImportMenu(group.Path, group.Path));
        flyout.Items.Add(new MenuFlyoutSeparator());

        MenuFlyoutItem rename = MenuItem(AppText.Get("Rename_3064d79"), "\uE70F", async () =>
            await RenameGroupAsync(group));
        flyout.Items.Add(rename);
        flyout.Items.Add(new MenuFlyoutSeparator());
        MenuFlyoutItem delete = MenuItem(AppText.Get("Delete_e2d0a54"), "\uE74D", async () =>
            await DeleteGroupAsync(group));
        delete.Foreground = (Brush)Application.Current.Resources["SystemFillColorCriticalBrush"];
        delete.IsEnabled = !group.IsDefault;
        flyout.Items.Add(delete);
        return flyout;
    }

    private MenuFlyout CreateLibraryHeaderContextFlyout()
    {
        MenuFlyout flyout = new();
        flyout.Items.Add(MenuItem(AppText.Get("CreateGroup_35be9c5"), "\uE8F4", async () =>
            await ShowCreateGroupDialogAsync(libraryRootPath)));
        flyout.Items.Add(CreateImportMenu(defaultGroupPath, libraryRootPath));
        flyout.Items.Add(new MenuFlyoutSeparator());
        flyout.Items.Add(MenuItem(AppText.Get("CloudSync_133e3a8"), "\uE753", async () =>
            await RunMenuActionAsync(AppText.Get("CloudSync_b656469"), ShowCloudSyncSetupAsync)));
        return flyout;
    }

    private MenuFlyout CreateLinkedFolderContextFlyout(SidebarLinkedFolderItem folder, bool isRoot = false, bool fromToolbar = false)
    {
        MenuFlyout flyout = new();
        if (!fromToolbar)
        {
            flyout.Items.Add(MenuItem(AppText.Get("Open_ed077f3"), "\uE8A7", async () => await OpenLinkedFolderAsync(folder.Path)));
            flyout.Items.Add(MenuItem(AppText.Get("NewFile"), "\uE70F", async () =>
            {
                if (!Directory.Exists(folder.Path))
                {
                    await ShowErrorDialogAsync(AppText.Get("CouldnTCreateTheFile_4f66685"), AppText.Get("TheLocalFolderIsUnavailable_f610945"));
                    return;
                }
                SetActiveGroup(folder.Path);
                await CreateNewFileAsync();
            }));
            flyout.Items.Add(MenuItem(AppText.Get("NewFolder"), "\uE8F4", async () => await ShowCreateGroupDialogAsync(folder.Path)));
        }
        flyout.Items.Add(CreateImportMenu(folder.Path, folder.Path));
        flyout.Items.Add(new MenuFlyoutSeparator());
        flyout.Items.Add(MenuItem(AppText.Get("OpenInFileExplorer_0957afc"), "\uE8A7", () =>
            RevealInFileExplorer(folder.Path)));
        isRoot |= LinkedStorageHeader.MenuItems.OfType<NavigationViewItem>().Any(item =>
            item.DataContext is SidebarLinkedFolderItem root && string.Equals(root.Path, folder.Path, StringComparison.OrdinalIgnoreCase));
        if (!isRoot && IsPathInside(folder.Path, CloudDataPath))
            flyout.Items.Add(MenuItem(AppText.Get("Rename_3064d79"), "\uE70F", async () => await RunCloudActionAsync(() => RenameCloudFolderAsync(folder))));
        if (isRoot)
        {
            flyout.Items.Add(new MenuFlyoutSeparator());
            flyout.Items.Add(MenuItem(AppText.Get("RemoveLinkedFolder_1755f0f"), "\uE74D", async () => await RemoveLinkedFolderAsync(folder)));
        }
        return flyout;
    }

    private static MenuFlyoutItem MenuItem(string text, string glyph, Action action)
    {
        MenuFlyoutItem item = new()
        {
            Text = text,
            Icon = new FontIcon { Glyph = glyph },
        };
        item.Click += (_, _) => action();
        return item;
    }

    private MenuFlyoutSubItem CreateImportMenu(
        string fileDestinationPath,
        string folderDestinationPath)
    {
        MenuFlyoutSubItem import = new()
        {
            Text = AppText.Get("Import_ea94509"),
            Icon = new FontIcon { Glyph = "\uE8B5" },
        };
        import.Items.Add(MenuItem(AppText.Get("ChooseFiles"), "\uE8B5", async () =>
            await ImportFilesAsync(fileDestinationPath)));
        import.Items.Add(MenuItem(AppText.Get("ChooseFolder"), "\uE8B7", async () =>
            await ImportFolderAsync(folderDestinationPath)));
        return import;
    }

    private async Task ShowCreateGroupDialogAsync(string parentPath)
    {
        if (!IsDrawingVisible(parentPath)) return;
        bool isLocal = !libraryWorkspace.IsInLibrary(parentPath);
        string suggestedName = GetAvailableGroupName(parentPath);
        string? name = await ShowNameDialogAsync(
            isLocal ? AppText.Get("CreateFolder_82b9e1e") : AppText.Get("CreateGroup_35be9c5"),
            isLocal ? AppText.Get("FolderName_14d34ed") : AppText.Get("GroupName_762ebb7"),
            suggestedName,
            AppText.Get("Create_4759498"));
        if (name is null)
        {
            return;
        }

        try
        {
            if (!isLocal) EnsureGroupNameAvailable(parentPath, name);
            string groupPath = GetWorkspaceForPath(parentPath).CreateGroup(parentPath, name);
            QueueCloudUpload(groupPath, isFolder: true);
            if (isLocal)
            {
                await LoadLinkedFolderContentsAsync(parentPath);
                await LoadLinkedFolderContentsAsync(groupPath);
            }
            SetActiveGroup(groupPath);
            RefreshRecentDocumentNavigationItems();
            ShowPage(MainPage.FileHome);
            var row = isLocal ? FindLinkedFolderNavigationItem(groupPath) : groupNavigationItems.GetValueOrDefault(groupPath);
            if (row is not null) SidebarNavigation.Reveal(ShellNavigationView, row, focus: true);
            ViewModel.StatusText = AppText.Format("Created_304b99c", Path.GetFileName(groupPath));
        }
        catch (Exception exception)
        {
            await ShowErrorDialogAsync(AppText.Get("CouldnTCreateTheGroup_a7b8b8d"), exception.Message);
        }
    }

    private async Task ImportFilesAsync(string destinationGroupPath)
    {
        if (!IsDrawingVisible(destinationGroupPath)) return;
        try
        {
            FileOpenPicker picker = new()
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                ViewMode = PickerViewMode.List,
            };
            picker.FileTypeFilter.Add(".excalidraw");
            picker.FileTypeFilter.Add(".json");
            picker.FileTypeFilter.Add(".png");
            picker.FileTypeFilter.Add(".svg");
            nint windowHandle = WinRT.Interop.WindowNative.GetWindowHandle(this);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, windowHandle);

            IReadOnlyList<StorageFile> selection = await picker.PickMultipleFilesAsync();
            if (selection.Count == 0)
            {
                return;
            }

            IReadOnlyList<string> imported = await GetWorkspaceForPath(destinationGroupPath).ImportAsync(
                selection.Select(file => file.Path),
                destinationGroupPath);
            foreach (string path in imported)
            {
                AddOrPromoteRecentDocument(path);
                QueueCloudUpload(path);
            }
            if (!libraryWorkspace.IsInLibrary(destinationGroupPath)) await LoadLinkedFolderContentsAsync(destinationGroupPath);
            SetActiveGroup(destinationGroupPath);
            RefreshRecentDocumentNavigationItems();
            QueueMissingFileCovers();
            ShowPage(MainPage.FileHome);
            ViewModel.StatusText = imported.Count == 1
                ? AppText.Get("ImportedFile_db4f904")
                : AppText.Format("ImportedFiles_4b79d3e", imported.Count);
        }
        catch (Exception exception)
        {
            await ShowErrorDialogAsync(AppText.Get("CouldnTImportTheFiles_b40118d"), exception.Message);
        }
    }

    private async Task ImportFolderAsync(string destinationParentPath)
    {
        if (!IsDrawingVisible(destinationParentPath)) return;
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
            if (folder is null)
            {
                return;
            }

            IReadOnlyList<string> imported = await GetWorkspaceForPath(destinationParentPath).ImportFolderAsync(
                folder.Path,
                destinationParentPath);
            foreach (string path in imported)
            {
                AddOrPromoteRecentDocument(path);
                QueueCloudUpload(path);
            }
            QueueCloudUpload(destinationParentPath, isFolder: true);
            if (!libraryWorkspace.IsInLibrary(destinationParentPath)) await LoadLinkedFolderContentsAsync(destinationParentPath);
            SetActiveGroup(destinationParentPath);
            RefreshRecentDocumentNavigationItems();
            QueueMissingFileCovers();
            ShowPage(MainPage.FileHome);
            ViewModel.StatusText = AppText.Format("Imported_eb52c00", folder.Name);
        }
        catch (Exception exception)
        {
            await ShowErrorDialogAsync(AppText.Get("CouldnTImportTheFolder_f6ff62f"), exception.Message);
        }
    }

    private async Task<string?> RenameDocumentAsync(SidebarDocumentItem document, string? proposedName = null,
        bool automation = false, CancellationToken token = default)
    {
        string sourcePath = document.Path;
        string? name = await ShowNameDialogAsync(
            AppText.Get("RenameFile_e3526ab"),
            AppText.Get("FileName"),
            proposedName ?? document.DisplayName,
            AppText.Get("Rename_3064d79"));
        if (name is null)
        {
            return null;
        }

        token.ThrowIfCancellationRequested();
        await documentTransitionGate.WaitAsync(token);
        try
        {
            if (automation) await EnsureAiFileAllowedAsync(sourcePath, token);
            bool wasActive = string.Equals(
                currentDocumentPath,
                sourcePath,
                StringComparison.OrdinalIgnoreCase);
            if (wasActive && !await FlushCurrentDocumentAsync())
            {
                return null;
            }
            if (!await FlushPresentationSettingsAsync()) return null;

            string destination;
            if (wasActive) await documentSaveGate.WaitAsync(token);
            try
            {
                if (wasActive && !string.Equals(documentSyncSession.LoadedPath, sourcePath, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(AppText.Get("WaitForTheCurrentDrawing_a06e8fc"));
                if (automation && !IsAutomationFileAllowed(sourcePath))
                    throw new UnauthorizedAccessException(AppText.Get("AIAndMCPAccessIs_fe5aaff"));
                token.ThrowIfCancellationRequested();
                if (IsPathInside(sourcePath, CloudDataPath))
                {
                    var cloudMove = CloudSessionForPath(sourcePath) ?? throw new IOException(AppText.Get("ReconnectCloudStorageBeforeRenaming_35d03ac"));
                    destination = Path.Combine(Path.GetDirectoryName(sourcePath)!, name + Path.GetExtension(sourcePath));
                    await cloudMove.Synchronizer.MoveLocalAsync(sourcePath, destination, token);
                    SuppressCloudCatalogEntry(cloudMove, sourcePath);
                }
                else destination = libraryWorkspace.IsInLibrary(sourcePath)
                    ? libraryWorkspace.RenameFile(sourcePath, name) : RenameExternalFile(sourcePath, name);
                if (wasActive)
                {
                    RelocateRetainedDocument(sourcePath, destination);
                }
                preferencesService.TransferFileRank(sourcePath, destination, append: false);
                RelocateAutomationFileAccess(sourcePath, destination);
                temporaryDocuments.Relocate(sourcePath, destination);
                if (!libraryWorkspace.IsInLibrary(sourcePath)) ViewModel.RemoveRecentDocument(sourcePath);
                AddOrPromoteRecentDocument(destination);
                RenameDocumentNavigationItem(sourcePath, destination);
                await RelocatePresentationAsync(sourcePath, destination);
                await RelocateFileHistoryAsync(sourcePath, destination);
            }
            finally { if (wasActive) documentSaveGate.Release(); }
            await RefreshLinkedDocumentFolderAsync(destination);
            RefreshRecentDocumentNavigationItems();
            if (wasActive)
            {
                QueueFileHistoryRefresh();
                InvalidatePresentation(delayed: true);
                if (documentSyncSession.IsDirty) ScheduleDocumentAutosave();
            }
            QueueMissingFileCovers();
            ViewModel.StatusText = AppText.Format("RenamedTo_c654cba", Path.GetFileNameWithoutExtension(destination));
            return destination;
        }
        catch (Exception exception) when (!automation)
        {
            await ShowErrorDialogAsync(AppText.Get("CouldnTRenameTheFile_7898d0f"), exception.Message);
            return null;
        }
        finally { documentTransitionGate.Release(); }
    }

    private async Task DuplicateDocumentAsync(SidebarDocumentItem document)
    {
        try
        {
            if (!await FlushPresentationSettingsAsync()) return;
            string destination = libraryWorkspace.IsInLibrary(document.Path)
                ? libraryWorkspace.DuplicateFile(document.Path)
                : DuplicateExternalFile(document.Path);
            await presentationStore.CopyAsync(document.Path, destination);
            AddOrPromoteRecentDocument(destination);
            await RefreshLinkedDocumentFolderAsync(destination);
            SetActiveGroup(Path.GetDirectoryName(destination) ?? activeGroupPath);
            RefreshRecentDocumentNavigationItems();
            QueueMissingFileCovers();
            ViewModel.StatusText = AppText.Format("Duplicated_8b46551", document.DisplayName);
        }
        catch (Exception exception)
        {
            await ShowErrorDialogAsync(AppText.Get("CouldnTDuplicateTheFile_8e0abc8"), exception.Message);
        }
    }

    private async Task<string?> MoveDocumentAsync(
        SidebarDocumentItem document,
        string destinationGroupPath,
        bool activateDestination = true,
        bool refreshNavigation = true,
        bool updateFileRank = true,
        bool reopenMovedDrawing = true)
    {
        string sourcePath = document.Path;
        try
        {
            string automationKey = AutomationDrawingKey(sourcePath);
            bool wasActive = string.Equals(
                currentDocumentPath,
                sourcePath,
                StringComparison.OrdinalIgnoreCase);
            if (wasActive && !await FlushCurrentDocumentAsync())
            {
                return null;
            }
            if (!await FlushPresentationSettingsAsync()) return null;
            string destination = FindAvailableDestination(
                destinationGroupPath,
                Path.GetFileName(sourcePath));
            bool sourceManaged = libraryCatalog.Contains(sourcePath), destinationManaged = libraryCatalog.Contains(destination);
            bool editorRelocated = false;
            if (sourceManaged && destinationManaged) libraryWorkspace.MoveFile(sourcePath, destination);
            else
            {
                if ((sourceManaged || destinationManaged) && !libraryCatalog.IsInitialized)
                    throw new InvalidOperationException(AppText.Get("TheMyFilesCatalogIs_89998dd"));
                var cloudMove = CloudSessionForPath(sourcePath);
                if (cloudMove is not null && IsPathInside(destination, cloudMove.Synchronizer.CacheRoot))
                {
                    if (wasActive) await documentSaveGate.WaitAsync();
                    try
                    {
                        if (wasActive && !string.Equals(documentSyncSession.LoadedPath, sourcePath, StringComparison.OrdinalIgnoreCase))
                            throw new IOException(AppText.Get("TheActiveDrawingChangedBefore_f3ecc96"));
                        await cloudMove.Synchronizer.MoveLocalAsync(sourcePath, destination);
                        SuppressCloudCatalogEntry(cloudMove, sourcePath);
                        if (wasActive) { RelocateRetainedDocument(sourcePath, destination); editorRelocated = true; }
                    }
                    finally { if (wasActive) documentSaveGate.Release(); }
                }
                else File.Move(sourcePath, destination);
                if (destinationManaged) libraryCatalog.RegisterFile(destination);
            }
            TransferAutomationFileAccess(automationKey, destination);
            await RelocatePresentationAsync(sourcePath, destination);
            await RelocateFileHistoryAsync(sourcePath, destination);
            if (updateFileRank)
            {
                preferencesService.TransferFileRank(sourcePath, destination, append: true);
            }
            if (sourceManaged && !destinationManaged) libraryCatalog.Forget(sourcePath);
            if (!sourceManaged) temporaryDocuments.Close(sourcePath);
            if (!sourceManaged || !destinationManaged) ViewModel.RemoveRecentDocument(sourcePath);
            AddOrPromoteRecentDocument(destination);
            if (refreshNavigation)
            {
                await RefreshLinkedDocumentFolderAsync(sourcePath);
                if (!string.Equals(Path.GetDirectoryName(sourcePath), Path.GetDirectoryName(destination), StringComparison.OrdinalIgnoreCase))
                    await RefreshLinkedDocumentFolderAsync(destination);
            }
            if (activateDestination)
            {
                SetActiveGroup(destinationGroupPath);
            }
            if (refreshNavigation)
            {
                RefreshRecentDocumentNavigationItems();
            }
            if (editorRelocated)
            {
                QueueFileHistoryRefresh();
                InvalidatePresentation(delayed: true);
                if (documentSyncSession.IsDirty) ScheduleDocumentAutosave();
            }
            else if (wasActive)
            {
                ResetCurrentDocumentState();
                if (reopenMovedDrawing) await OpenDocumentAsync(destination);
            }
            ViewModel.StatusText = AppText.Format("Moved_f5586aa", document.DisplayName);
            return destination;
        }
        catch (Exception exception)
        {
            await ShowErrorDialogAsync(AppText.Get("CouldnTMoveTheFile_08aed8e"), exception.Message);
            return null;
        }
    }

    private async Task DeleteDocumentAsync(SidebarDocumentItem document)
    {
        bool managed = libraryWorkspace.IsInLibrary(document.Path);
        bool cloud = IsPathInside(document.Path, CloudDataPath);
        if (!managed && !await ConfirmDestructiveActionAsync(AppText.Get("DeleteFile_37c5b89"),
            AppText.Format(cloud ? "DeleteCloudDrawingExplanation" : "DeleteLocalDrawingExplanation", document.DisplayName),
            AppText.Get("Delete_e2d0a54")))
        {
            return;
        }

        if (cloud) await documentTransitionGate.WaitAsync();
        try
        {
            void Recycle(string path) => FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
            bool wasActive = string.Equals(
                currentDocumentPath,
                document.Path,
                StringComparison.OrdinalIgnoreCase);
            if (wasActive && !await FlushCurrentDocumentAsync())
            {
                return;
            }
            if (!await FlushPresentationSettingsAsync()) return;
            if (managed) libraryCatalog.MoveToTrash(document.Path);
            else
            {
                if (cloud)
                {
                    var session = CloudSessionForPath(document.Path) ?? throw new IOException(AppText.Get("ReconnectCloudStorageBeforeDeleting_095ce55"));
                    await documentSaveGate.WaitAsync(session.Cancellation.Token);
                    try
                    {
                        await session.Synchronizer.DeleteLocalDrawingAsync(document.Path, Recycle, session.Cancellation.Token);
                        SuppressCloudCatalogEntry(session, document.Path);
                        if (wasActive) ResetCurrentDocumentState();
                    }
                    finally { documentSaveGate.Release(); }
                    session.NextAttempt = DateTimeOffset.MinValue;
                    QueueCloudUpload(document.Path);
                }
                else Recycle(document.Path);
                await RemovePresentationAsync(document.Path);
                await RemoveFileHistoryAsync(document.Path);
                preferencesService.RemoveFileRanksUnder(document.Path);
                if (libraryCatalog.Contains(document.Path)) libraryCatalog.Forget(document.Path);
            }
            ViewModel.RemoveRecentDocument(document.Path);
            await RefreshLinkedDocumentFolderAsync(document.Path);
            RefreshRecentDocumentNavigationItems();
            if (wasActive)
            {
                if (!cloud) ResetCurrentDocumentState();
                ShowPage(MainPage.FileHome);
            }
            ViewModel.StatusText = managed ? AppText.Format("MovedToRecentlyDeleted_4644633", document.DisplayName)
                : AppText.Format("MovedTo_2359ac2", document.DisplayName) + AppText.Get("RecycleBin_fa56abc");
        }
        catch (Exception exception)
        {
            await ShowErrorDialogAsync(AppText.Get("CouldnTDeleteTheFile_d1dd10a"), exception.Message);
        }
        finally { if (cloud) documentTransitionGate.Release(); }
    }

    private async Task RenameGroupAsync(SidebarGroupItem group)
    {
        string? name = await ShowNameDialogAsync(
            AppText.Get("RenameGroup_98d254a"),
            AppText.Get("GroupName_762ebb7"),
            group.DisplayName,
            AppText.Get("Rename_3064d79"));
        if (name is null)
        {
            return;
        }

        await documentTransitionGate.WaitAsync();
        try
        {
            EnsureGroupNameAvailable(Path.GetDirectoryName(group.Path)!, name, group.Path);
            if (group.IsDefault)
            {
                await RenameDefaultGroupAsync(name);
                return;
            }
            string? retainedRelativePath = CurrentDocumentRelativeTo(group.Path);
            string? retainedDocumentPath = currentDocumentPath;
            if (retainedRelativePath is not null && !await FlushCurrentDocumentAsync())
            {
                return;
            }
            if (!await FlushPresentationSettingsAsync()) return;
            string destination;
            if (retainedRelativePath is not null) await documentSaveGate.WaitAsync();
            try
            {
                if (retainedRelativePath is not null && (pendingDocumentLoad is not null ||
                    !string.Equals(documentSyncSession.LoadedPath, retainedDocumentPath, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException(AppText.Get("WaitForTheCurrentDrawing_7e3d26a"));
                destination = libraryWorkspace.RenameGroup(group.Path, name);
                if (retainedRelativePath is not null)
                    RelocateRetainedDocument(retainedDocumentPath!, Path.Combine(destination, retainedRelativePath));
            }
            finally { if (retainedRelativePath is not null) documentSaveGate.Release(); }
            await RelocatePresentationAsync(group.Path, destination);
            await RelocateFileHistoryAsync(group.Path, destination);
            preferencesService.TransferFileRanksUnder(group.Path, destination);
            AddDocumentsUnder(destination);
            activeGroupPath = IsPathInside(activeGroupPath, group.Path)
                ? Path.Combine(destination, Path.GetRelativePath(group.Path, activeGroupPath))
                : activeGroupPath;
            RefreshRecentDocumentNavigationItems();
            if (retainedRelativePath is not null)
            {
                QueueFileHistoryRefresh();
                InvalidatePresentation(delayed: true);
                if (documentSyncSession.IsDirty) ScheduleDocumentAutosave();
            }
            ViewModel.StatusText = AppText.Format("RenamedGroupTo_562d503", Path.GetFileName(destination));
        }
        catch (Exception exception)
        {
            await ShowErrorDialogAsync(AppText.Get("CouldnTRenameTheGroup_8cdeb13"), exception.Message);
        }
        finally { documentTransitionGate.Release(); }
    }

    private void RelocateRetainedDocument(string sourcePath, string destination)
    {
        // Back navigation keeps a cached editor. Updating its save path must not
        // reopen it or change the current page, scene, selection or undo history.
        if (!documentSyncSession.TryRelocate(sourcePath, destination))
            throw new InvalidOperationException(AppText.Get("TheCurrentDrawingChangedWhile_ac891d3"));
        currentDocumentPath = destination;
        if (securityLockedDocumentPath is not null) securityLockedDocumentPath = destination;
        if (string.Equals(startupDocumentPath, sourcePath, StringComparison.OrdinalIgnoreCase)) startupDocumentPath = destination;
        ViewModel.DocumentName = currentCollaborationRoom?.Name ?? Path.GetFileNameWithoutExtension(destination);
        if (string.Equals(historyPanelPath, sourcePath, StringComparison.OrdinalIgnoreCase)) historyPanelPath = destination;
        if (presentationPanelKey == PresentationConfigurationStore.FileKey(sourcePath))
            presentationPanelKey = PresentationConfigurationStore.FileKey(destination);
        if (administrationChangedDocuments.Remove(sourcePath)) administrationChangedDocuments.Add(destination);
    }

    private async Task DeleteGroupAsync(SidebarGroupItem group)
    {
        if (group.IsDefault || string.Equals(Path.GetFullPath(group.Path), defaultGroupPath, StringComparison.OrdinalIgnoreCase)) return;
        if (!await ConfirmDestructiveActionAsync(
            AppText.Format("AreYouSureToDelete_09dcf7c", group.DisplayName),
            AppText.Get("DeleteGroupDrawingsExplanation"), AppText.Get("Delete_e2d0a54")))
        {
            return;
        }

        try
        {
            string? openDrawing = CurrentDocumentRelativeTo(group.Path) is null ? null : currentDocumentPath;
            if (openDrawing is not null &&
                (!await PrepareCanvasExitAsync() || !await FlushCurrentDocumentAsync())) return;
            if (!await FlushPresentationSettingsAsync() || isDisposed ||
                (CurrentDocumentRelativeTo(group.Path) is not null && currentDocumentPath != openDrawing)) return;
            try { libraryCatalog.DeleteGroupAndTrashDrawings(group.Path); }
            finally { RefreshAfterDeletingGroup(group.Path, openDrawing); }
            ViewModel.StatusText = AppText.Get("DeleteGroupCompleted");
        }
        catch (Exception exception)
        {
            if (!isDisposed) await ShowErrorDialogAsync(AppText.Get("CouldnTDeleteTheGroup_89573c4"), exception.Message);
        }
    }

    private void RefreshAfterDeletingGroup(string deletedGroup, string? openDrawing)
    {
        bool drawingWasDeleted = openDrawing is not null && openDrawing == currentDocumentPath && !File.Exists(openDrawing);
        if (drawingWasDeleted) ResetCurrentDocumentState();

        bool groupWasDeleted = IsPathInside(activeGroupPath, deletedGroup) && !Directory.Exists(activeGroupPath);
        MainPage destination = MainPage.FileHome;
        if (groupWasDeleted)
        {
            string parent = Path.GetDirectoryName(deletedGroup)!;
            if (string.Equals(parent, libraryRootPath, StringComparison.OrdinalIgnoreCase))
            {
                activeGroupPath = defaultGroupPath;
                destination = MainPage.Home;
            }
            else activeGroupPath = parent;
        }

        LoadDefaultLibraryDocuments();
        if (currentPage == MainPage.Trash) RefreshTrash();
        if ((currentPage == MainPage.Canvas && drawingWasDeleted) || (currentPage == MainPage.FileHome && groupWasDeleted))
            ShowPage(destination, PageTransitionDirection.Backward);
        if (currentPage == MainPage.Settings && drawingWasDeleted && settingsReturnPage == MainPage.Canvas)
            settingsReturnPage = destination;
    }

    private void OpenGroup(string groupPath)
    {
        SetActiveGroup(groupPath);
        ShowPage(MainPage.FileHome);
    }

    private void AddGroupDestinations(
        IList<MenuFlyoutItemBase> items,
        string parentPath,
        SidebarDocumentItem document)
    {
        foreach (string groupPath in Directory
            .EnumerateDirectories(parentPath, "*", SearchOption.TopDirectoryOnly)
            .OrderBy(Path.GetFileName, StringComparer.CurrentCultureIgnoreCase))
        {
            if (!string.Equals(
                Path.GetDirectoryName(document.Path),
                groupPath,
                StringComparison.OrdinalIgnoreCase))
            {
                MenuFlyoutItem item = MenuItem(GetGroupDisplayName(groupPath), "\uE8B7", async () =>
                    await MoveDocumentAsync(document, groupPath));
                items.Add(item);
            }
            AddGroupDestinations(items, groupPath, document);
        }
    }

    private async Task<string?> ShowNameDialogAsync(
        string title,
        string label,
        string initialValue,
        string primaryButtonText)
    {
        TextBox textBox = new()
        {
            Header = label,
            Text = initialValue,
            SelectionStart = 0,
            SelectionLength = initialValue.Length,
        };
        ContentDialog dialog = new()
        {
            XamlRoot = RootGrid.XamlRoot,
            Title = title,
            Content = textBox,
            PrimaryButtonText = primaryButtonText,
            CloseButtonText = AppText.Get("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(initialValue),
        };
        textBox.TextChanged += (_, _) =>
            dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(textBox.Text);
        ContentDialogResult result = await dialog.ShowAsync();
        return result == ContentDialogResult.Primary ? textBox.Text.Trim() : null;
    }

    private async Task<bool> ConfirmDestructiveActionAsync(string title, string message, string actionText)
    {
        ContentDialog dialog = new()
        {
            XamlRoot = RootGrid.XamlRoot,
            RequestedTheme = RootGrid.ActualTheme,
            Title = title,
            Content = message,
            PrimaryButtonText = actionText,
            CloseButtonText = AppText.Get("Cancel"),
        };
        DialogButtonRoles.Apply(dialog, destructive: true);
        dialog.Opened += (_, _) =>
        {
            if (FocusManager.FindLastFocusableElement(dialog) is Button { Name: "CloseButton" } cancelButton)
                cancelButton.Focus(FocusState.Programmatic);
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private async Task ShowErrorDialogAsync(string title, string message)
    {
        ContentDialog dialog = new()
        {
            XamlRoot = RootGrid.XamlRoot,
            Title = title,
            Content = message,
            CloseButtonText = AppText.Get("ActionOkay"),
        };
        await dialog.ShowAsync();
    }

    private string GetAvailableGroupName(string parentPath)
    {
        const string baseName = "New Group";
        HashSet<string> names = Directory.Exists(parentPath)
            ? Directory.EnumerateDirectories(parentPath).Select(GetGroupDisplayName).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : [];
        for (int index = 0; ; index++)
        {
            string name = index == 0 ? baseName : $"{baseName} {index}";
            if (!names.Contains(name) && !Directory.Exists(Path.Combine(parentPath, name)) && !File.Exists(Path.Combine(parentPath, name)))
            {
                return name;
            }
        }
    }

    private void AddDocumentsUnder(string groupPath)
    {
        foreach (var item in libraryCatalog.AllItems().Where(item => item.Kind == ExcalidrawZ.Domain.Documents.LibraryItemKind.File && IsPathInside(item.Path, groupPath)))
            AddOrPromoteRecentDocument(item.Path);
    }

    private string? CurrentDocumentRelativeTo(string groupPath)
    {
        return currentDocumentPath is not null &&
            IsPathInside(Path.GetDirectoryName(currentDocumentPath) ?? currentDocumentPath, groupPath)
            ? Path.GetRelativePath(groupPath, currentDocumentPath)
            : null;
    }

    private void ResetCurrentDocumentState()
    {
        CancelScheduledAutosave();
        CancelScheduledAppStateAutosave();
        activeCanvasSession.ResetDocumentSync();
        activeCanvasSession.DeletedDrawing = null;
        currentDocumentPath = null;
        activeCanvasSession.DocumentProtectionId = null;
        ResetFileHistorySession();
        ResetPresentationSession();
        ViewModel.DocumentName = AppText.Get("NoDocument");
        ViewModel.IsDirty = false;
    }

    private static string RenameExternalFile(string path, string name)
    {
        string destination = Path.Combine(
            Path.GetDirectoryName(path) ?? string.Empty,
            $"{name}{Path.GetExtension(path)}");
        File.Move(path, destination);
        return destination;
    }

    private static string DuplicateExternalFile(string path)
    {
        string directory = Path.GetDirectoryName(path) ?? string.Empty;
        string destination = FindAvailableDestination(directory, Path.GetFileName(path));
        File.Copy(path, destination);
        return destination;
    }

    private static string FindAvailableDestination(string directory, string fileName)
    {
        string displayName = Path.GetFileNameWithoutExtension(fileName);
        string extension = Path.GetExtension(fileName);
        for (int index = 0; ; index++)
        {
            string candidate = Path.Combine(
                directory,
                index == 0 ? fileName : $"{displayName}-{index}{extension}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate))
            {
                return candidate;
            }
        }
    }

    private static void RevealInFileExplorer(string path)
    {
        string arguments = File.Exists(path) ? $"/select,\"{path}\"" : $"\"{path}\"";
        Process.Start(new ProcessStartInfo("explorer.exe", arguments)
        {
            UseShellExecute = true,
        });
    }
}
