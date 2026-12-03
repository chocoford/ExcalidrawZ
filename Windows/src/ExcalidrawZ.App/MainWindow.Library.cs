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
        flyout.Items.Add(MenuItem("Open", "\uE8A7", async () =>
            await OpenDocumentFromItemAsync(document)));
        flyout.Items.Add(MenuItem("Rename", "\uE70F", async () =>
            await RenameDocumentAsync(document)));
        flyout.Items.Add(MenuItem("Duplicate", "\uE8C8", async () =>
            await DuplicateDocumentAsync(document)));
        if (AppFeatureAvailability.ContentEncryption && libraryWorkspace.IsInLibrary(document.Path))
            flyout.Items.Add(MenuItem("Lock drawing", "\uE72E", async () => await LockDrawingAsync(document.Path)));

        MenuFlyoutSubItem moveMenu = new()
        {
            Text = "Move to",
            Icon = new FontIcon { Glyph = "\uE8DE" },
        };
        AddGroupDestinations(moveMenu.Items, libraryRootPath, document);
        if (CloudSessionForPath(document.Path) is not null)
            moveMenu.Items.Insert(0, MenuItem("Within this cloud folder…", "\uE8B7", async () => await RunCloudActionAsync(() => MoveDrawingWithinCloudAsync(document))));
        moveMenu.IsEnabled = moveMenu.Items.Count > 0;
        flyout.Items.Add(moveMenu);

        if (!libraryWorkspace.IsInLibrary(document.Path))
        {
            flyout.Items.Add(new MenuFlyoutSeparator());
            flyout.Items.Add(MenuItem("Show in File Explorer", "\uE8B7", () =>
                RevealInFileExplorer(document.Path)));
        }
        flyout.Items.Add(new MenuFlyoutSeparator());
        var delete = MenuItem("Delete", "\uE74D", async () => await DeleteDocumentAsync(document));
        delete.Foreground = (Brush)Application.Current.Resources["SystemFillColorCriticalBrush"];
        flyout.Items.Add(delete);
        return flyout;
    }

    private void FileHomeMoreButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement target)
        {
            return;
        }

        if (isTemporaryFileHome) { CreateTemporaryGroupMenu().ShowAt(target); return; }

        string groupPath = Path.GetFullPath(activeGroupPath);
        if (FindLinkedFolderRoot(groupPath) is not null && !libraryWorkspace.IsInLibrary(groupPath))
        {
            CreateLinkedFolderContextFlyout(new SidebarLinkedFolderItem(Path.GetFileName(groupPath), groupPath))
                .ShowAt(target);
            return;
        }
        if (!Directory.Exists(groupPath) || !libraryWorkspace.IsInLibrary(groupPath))
        {
            SetActiveGroup(defaultGroupPath);
            groupPath = activeGroupPath;
        }

        CreateGroupContextFlyout(CreateSidebarGroup(groupPath), includeOpen: false)
            .ShowAt(target);
    }

    private MenuFlyout CreateGroupContextFlyout(
        SidebarGroupItem group,
        bool includeOpen = true)
    {
        MenuFlyout flyout = new();
        if (includeOpen)
        {
            flyout.Items.Add(MenuItem("Open", "\uE8A7", () => OpenGroup(group.Path)));
        }

        flyout.Items.Add(MenuItem("New file", "\uE70F", async () =>
        {
            SetActiveGroup(group.Path);
            await CreateNewFileAsync();
        }));
        flyout.Items.Add(MenuItem("Create subgroup", "\uE8F4", async () =>
            await ShowCreateGroupDialogAsync(group.Path)));
        flyout.Items.Add(CreateImportMenu(group.Path, group.Path));
        flyout.Items.Add(new MenuFlyoutSeparator());

        MenuFlyoutItem rename = MenuItem("Rename", "\uE70F", async () =>
            await RenameGroupAsync(group));
        flyout.Items.Add(rename);
        flyout.Items.Add(new MenuFlyoutSeparator());
        MenuFlyoutItem delete = MenuItem("Delete", "\uE74D", async () =>
            await DeleteGroupAsync(group));
        delete.Foreground = (Brush)Application.Current.Resources["SystemFillColorCriticalBrush"];
        delete.IsEnabled = !group.IsDefault;
        flyout.Items.Add(delete);
        return flyout;
    }

    private MenuFlyout CreateLibraryHeaderContextFlyout()
    {
        MenuFlyout flyout = new();
        flyout.Items.Add(MenuItem("Create group", "\uE8F4", async () =>
            await ShowCreateGroupDialogAsync(libraryRootPath)));
        flyout.Items.Add(CreateImportMenu(defaultGroupPath, libraryRootPath));
        flyout.Items.Add(new MenuFlyoutSeparator());
        flyout.Items.Add(MenuItem("Cloud sync…", "\uE753", async () =>
            await RunMenuActionAsync("Cloud sync", ShowCloudSyncSetupAsync)));
        return flyout;
    }

    private MenuFlyout CreateLinkedFolderContextFlyout(SidebarLinkedFolderItem folder, bool isRoot = false)
    {
        MenuFlyout flyout = new();
        flyout.Items.Add(MenuItem("Open", "\uE8A7", async () => await OpenLinkedFolderAsync(folder.Path)));
        flyout.Items.Add(MenuItem("New file", "\uE70F", async () =>
        {
            if (!Directory.Exists(folder.Path))
            {
                await ShowErrorDialogAsync("Couldn’t create the file", "The local folder is unavailable.");
                return;
            }
            SetActiveGroup(folder.Path);
            await CreateNewFileAsync();
        }));
        flyout.Items.Add(MenuItem("New folder", "\uE8F4", async () => await ShowCreateGroupDialogAsync(folder.Path)));
        flyout.Items.Add(CreateImportMenu(folder.Path, folder.Path));
        flyout.Items.Add(new MenuFlyoutSeparator());
        flyout.Items.Add(MenuItem("Open in File Explorer", "\uE8A7", () =>
            RevealInFileExplorer(folder.Path)));
        isRoot |= LinkedStorageHeader.MenuItems.OfType<NavigationViewItem>().Any(item =>
            item.DataContext is SidebarLinkedFolderItem root && string.Equals(root.Path, folder.Path, StringComparison.OrdinalIgnoreCase));
        if (isRoot)
        {
            flyout.Items.Add(new MenuFlyoutSeparator());
            flyout.Items.Add(MenuItem("Remove linked folder", "\uE74D", async () => await RemoveLinkedFolderAsync(folder)));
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
            Text = "Import…",
            Icon = new FontIcon { Glyph = "\uE8B5" },
        };
        import.Items.Add(MenuItem("Choose files…", "\uE8B5", async () =>
            await ImportFilesAsync(fileDestinationPath)));
        import.Items.Add(MenuItem("Choose folder…", "\uE8B7", async () =>
            await ImportFolderAsync(folderDestinationPath)));
        return import;
    }

    private async Task ShowCreateGroupDialogAsync(string parentPath)
    {
        bool isLocal = !libraryWorkspace.IsInLibrary(parentPath);
        string suggestedName = GetAvailableGroupName(parentPath);
        string? name = await ShowNameDialogAsync(
            isLocal ? "Create folder" : "Create group",
            isLocal ? "Folder name" : "Group name",
            suggestedName,
            "Create");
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
            ViewModel.StatusText = $"Created {Path.GetFileName(groupPath)}";
        }
        catch (Exception exception)
        {
            await ShowErrorDialogAsync("Couldn’t create the group", exception.Message);
        }
    }

    private async void ImportFilesButton_Click(object sender, RoutedEventArgs e)
    {
        await ImportFilesAsync(activeGroupPath);
    }

    private async void ImportFolderButton_Click(object sender, RoutedEventArgs e)
    {
        await ImportFolderAsync(activeGroupPath);
    }

    private async Task ImportFilesAsync(string destinationGroupPath)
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
                ? "Imported 1 file"
                : $"Imported {imported.Count} files";
        }
        catch (Exception exception)
        {
            await ShowErrorDialogAsync("Couldn’t import the files", exception.Message);
        }
    }

    private async Task ImportFolderAsync(string destinationParentPath)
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
            ViewModel.StatusText = $"Imported {folder.Name}";
        }
        catch (Exception exception)
        {
            await ShowErrorDialogAsync("Couldn’t import the folder", exception.Message);
        }
    }

    private async Task RenameDocumentAsync(SidebarDocumentItem document, string? proposedName = null, CancellationToken token = default)
    {
        string sourcePath = document.Path;
        string? name = await ShowNameDialogAsync(
            "Rename file",
            "File name",
            proposedName ?? document.DisplayName,
            "Rename");
        if (name is null)
        {
            return;
        }

        token.ThrowIfCancellationRequested();
        await documentTransitionGate.WaitAsync(token);
        try
        {
            bool wasActive = string.Equals(
                currentDocumentPath,
                sourcePath,
                StringComparison.OrdinalIgnoreCase);
            if (wasActive && !await FlushCurrentDocumentAsync("renameFile"))
            {
                return;
            }
            if (!await FlushPresentationSettingsAsync()) return;

            string destination;
            if (wasActive) await documentSaveGate.WaitAsync(token);
            try
            {
                if (wasActive && !string.Equals(documentSyncSession.LoadedPath, sourcePath, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Wait for the current drawing to finish loading before renaming it.");
                token.ThrowIfCancellationRequested();
                if (IsPathInside(sourcePath, CloudDataPath))
                {
                    var cloudMove = CloudSessionForPath(sourcePath) ?? throw new IOException("Reconnect cloud storage before renaming this drawing.");
                    destination = Path.Combine(Path.GetDirectoryName(sourcePath)!, name + Path.GetExtension(sourcePath));
                    await cloudMove.Synchronizer.MoveLocalAsync(sourcePath, destination, token);
                }
                else destination = libraryWorkspace.IsInLibrary(sourcePath)
                    ? libraryWorkspace.RenameFile(sourcePath, name) : RenameExternalFile(sourcePath, name);
                if (wasActive)
                {
                    RelocateRetainedDocument(sourcePath, destination);
                }
                preferencesService.TransferFileRank(sourcePath, destination, append: false);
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
            ViewModel.StatusText = $"Renamed to {Path.GetFileNameWithoutExtension(destination)}";
        }
        catch (Exception exception)
        {
            await ShowErrorDialogAsync("Couldn’t rename the file", exception.Message);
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
            ViewModel.StatusText = $"Duplicated {document.DisplayName}";
        }
        catch (Exception exception)
        {
            await ShowErrorDialogAsync("Couldn’t duplicate the file", exception.Message);
        }
    }

    private async Task<string?> MoveDocumentAsync(
        SidebarDocumentItem document,
        string destinationGroupPath,
        bool activateDestination = true,
        bool refreshNavigation = true,
        bool updateFileRank = true)
    {
        string sourcePath = document.Path;
        try
        {
            bool wasActive = string.Equals(
                currentDocumentPath,
                sourcePath,
                StringComparison.OrdinalIgnoreCase);
            if (wasActive && !await FlushCurrentDocumentAsync("moveFile"))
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
                    throw new InvalidOperationException("The My Files catalog is not available.");
                var cloudMove = CloudSessionForPath(sourcePath);
                if (cloudMove is not null && IsPathInside(destination, cloudMove.Synchronizer.CacheRoot))
                {
                    if (wasActive) await documentSaveGate.WaitAsync();
                    try
                    {
                        if (wasActive && !string.Equals(documentSyncSession.LoadedPath, sourcePath, StringComparison.OrdinalIgnoreCase))
                            throw new IOException("The active drawing changed before it could be moved.");
                        await cloudMove.Synchronizer.MoveLocalAsync(sourcePath, destination);
                        if (wasActive) { RelocateRetainedDocument(sourcePath, destination); editorRelocated = true; }
                    }
                    finally { if (wasActive) documentSaveGate.Release(); }
                }
                else File.Move(sourcePath, destination);
                if (destinationManaged) libraryCatalog.RegisterFile(destination);
            }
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
            await RefreshLinkedDocumentFolderAsync(sourcePath);
            if (!string.Equals(Path.GetDirectoryName(sourcePath), Path.GetDirectoryName(destination), StringComparison.OrdinalIgnoreCase))
                await RefreshLinkedDocumentFolderAsync(destination);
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
                await OpenDocumentAsync(destination);
            }
            ViewModel.StatusText = $"Moved {document.DisplayName}";
            return destination;
        }
        catch (Exception exception)
        {
            await ShowErrorDialogAsync("Couldn’t move the file", exception.Message);
            return null;
        }
    }

    private async Task DeleteDocumentAsync(SidebarDocumentItem document)
    {
        bool managed = libraryWorkspace.IsInLibrary(document.Path);
        if (!await ConfirmDestructiveActionAsync(
            "Delete file?",
            managed ? $"{document.DisplayName} can be recovered from Recently Deleted with its history and presentation settings." : $"{document.DisplayName} can be restored from the Windows Recycle Bin.", "Delete"))
        {
            return;
        }

        try
        {
            bool wasActive = string.Equals(
                currentDocumentPath,
                document.Path,
                StringComparison.OrdinalIgnoreCase);
            if (wasActive && !await FlushCurrentDocumentAsync("deleteFile"))
            {
                return;
            }
            if (!await FlushPresentationSettingsAsync()) return;
            if (managed) libraryCatalog.MoveToTrash(document.Path);
            else
            {
                FileSystem.DeleteFile(
                    document.Path,
                    UIOption.OnlyErrorDialogs,
                    RecycleOption.SendToRecycleBin);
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
                ResetCurrentDocumentState();
                ShowPage(MainPage.FileHome);
            }
            ViewModel.StatusText = $"Moved {document.DisplayName} to " + (managed ? "Recently Deleted" : "Recycle Bin");
        }
        catch (Exception exception)
        {
            await ShowErrorDialogAsync("Couldn’t delete the file", exception.Message);
        }
    }

    private async Task RenameGroupAsync(SidebarGroupItem group)
    {
        string? name = await ShowNameDialogAsync(
            "Rename group",
            "Group name",
            group.DisplayName,
            "Rename");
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
            if (retainedRelativePath is not null && !await FlushCurrentDocumentAsync("renameGroup"))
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
                    throw new InvalidOperationException("Wait for the current drawing to finish loading before renaming its group.");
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
            ViewModel.StatusText = $"Renamed group to {Path.GetFileName(destination)}";
        }
        catch (Exception exception)
        {
            await ShowErrorDialogAsync("Couldn’t rename the group", exception.Message);
        }
        finally { documentTransitionGate.Release(); }
    }

    private void RelocateRetainedDocument(string sourcePath, string destination)
    {
        // Back navigation keeps a cached editor. Updating its save path must not
        // reopen it or change the current page, scene, selection or undo history.
        if (!documentSyncSession.TryRelocate(sourcePath, destination))
            throw new InvalidOperationException("The current drawing changed while it was being renamed.");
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
            $"Are you sure to delete the folder {group.DisplayName}?",
            $"{group.DisplayName} and everything inside it can be recovered from Recently Deleted with their history and presentation settings.", "Delete"))
        {
            return;
        }

        try
        {
            bool containsActiveDocument = CurrentDocumentRelativeTo(group.Path) is not null;
            if (containsActiveDocument && !await FlushCurrentDocumentAsync("deleteGroup"))
            {
                return;
            }
            if (!await FlushPresentationSettingsAsync()) return;
            libraryCatalog.MoveToTrash(group.Path);
            ViewModel.RemoveRecentDocumentsUnder(group.Path);
            if (containsActiveDocument)
            {
                ResetCurrentDocumentState();
            }
            activeGroupPath = defaultGroupPath;
            RefreshRecentDocumentNavigationItems();
            ShowPage(MainPage.FileHome);
            ViewModel.StatusText = $"Moved {group.DisplayName} to Recently Deleted";
        }
        catch (Exception exception)
        {
            await ShowErrorDialogAsync("Couldn’t delete the group", exception.Message);
        }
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
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(initialValue),
        };
        textBox.TextChanged += (_, _) =>
            dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(textBox.Text);
        ContentDialogResult result = await dialog.ShowAsync();
        return result == ContentDialogResult.Primary ? textBox.Text.Trim() : null;
    }

    private async Task<bool> ConfirmDestructiveActionAsync(string title, string message, string actionText = "Move to Recycle Bin")
    {
        ContentDialog dialog = new()
        {
            XamlRoot = RootGrid.XamlRoot,
            RequestedTheme = RootGrid.ActualTheme,
            Title = title,
            Content = message,
            PrimaryButtonText = actionText,
            CloseButtonText = "Cancel",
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
            CloseButtonText = "OK",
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
        pendingDocumentLoad?.Completion.TrySetCanceled();
        pendingDocumentLoad = null;
        pendingDocumentSnapshot?.Completion.TrySetCanceled();
        pendingDocumentSnapshot = null;
        documentSyncSession.Reset();
        currentDocumentPath = null;
        currentDocumentBase = null;
        currentDocumentDiskVersion = null;
        ResetFileHistorySession();
        ResetPresentationSession();
        ViewModel.DocumentName = "No document";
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
            if (!File.Exists(candidate))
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
