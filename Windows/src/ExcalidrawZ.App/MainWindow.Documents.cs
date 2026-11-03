using ExcalidrawZ.App.ViewModels;
using ExcalidrawZ.App.Views;
using ExcalidrawZ.Canvas.Bridge;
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
    private async void OpenButton_Click(object sender, RoutedEventArgs e)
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

            nint windowHandle = WinRT.Interop.WindowNative.GetWindowHandle(this);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, windowHandle);

            StorageFile? file = await picker.PickSingleFileAsync();
            if (file is null)
            {
                return;
            }

            await OpenDocumentAsync(file.Path);
        }
        catch (Exception exception)
        {
            ViewModel.StatusText = $"Open failed: {exception.Message}";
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

    private async Task OpenDocumentFromItemAsync(
        SidebarDocumentItem document,
        FrameworkElement? transitionSource = null)
    {
        try
        {
            await OpenDocumentAsync(document.Path, transitionSource);
        }
        catch (Exception exception)
        {
            ViewModel.StatusText = $"Open failed: {exception.Message}";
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
        if (isCreatingDocument)
        {
            return;
        }

        isCreatingDocument = true;
        try
        {
            if (!await FlushCurrentDocumentAsync("newFile"))
            {
                return;
            }
            InvalidateCurrentDocumentCoverIfNeeded();

            ViewModel.StatusText = "Creating new file…";
            _ = GetWorkspaceForPath(activeGroupPath);
            CreatedLibraryDocument created = await defaultLibraryDocuments.CreateAsync(
                activeGroupPath,
                initialAppState: SettingsViewControl.Preferences.CreateInitialAppState());
            await RefreshLinkedDocumentFolderAsync(created.Path);

            if (canvasHost is not null && ViewModel.IsCanvasReady)
            {
                await OpenDocumentAsync(created.Path);
                ViewModel.StatusText = "New file";
            }
            else
            {
                startupDocumentPath = created.Path;
                currentDocumentPath = created.Path;
                ViewModel.DocumentName = created.DisplayName;
                AddOrPromoteRecentDocument(created.Path);
                RefreshRecentDocumentNavigationItems();
                ViewModel.IsDirty = false;
                ViewModel.StatusText = "Preparing canvas…";
                UpdateEmptyStates();
                ShowPage(MainPage.Canvas);
            }
        }
        catch (Exception exception)
        {
            ViewModel.StatusText = $"New file failed: {exception.Message}";
        }
        finally
        {
            isCreatingDocument = false;
        }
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
            ViewModel.StatusText = $"Link folder failed: {exception.Message}";
        }
    }

    private async Task OpenDocumentAsync(
        string path,
        FrameworkElement? transitionSource = null)
    {
        if (isDisposed) return;
        string fullPath = Path.GetFullPath(path);
        long openGeneration = ++documentOpenRequestGeneration;
        if (canvasHost is null || !ViewModel.IsCanvasReady)
        {
            startupDocumentPath = fullPath;
            ShowPage(MainPage.Canvas);
            return;
        }

        if (documentTransitionGate.CurrentCount == 0) ShowFileOpenCover(fullPath);
        await documentTransitionGate.WaitAsync();
        MainPage sourcePage = currentPage;
        FileOpenTransition? fileOpenTransition = null;
        bool fileLoadStarted = false;
        try
        {
            if (isDisposed || openGeneration != documentOpenRequestGeneration) return;
            if (string.Equals(
                currentDocumentPath,
                fullPath,
                StringComparison.OrdinalIgnoreCase) &&
                string.Equals(
                    documentSyncSession.LoadedPath,
                fullPath,
                StringComparison.OrdinalIgnoreCase))
            {
                if (sourcePage == MainPage.Canvas)
                {
                    if (activeFileOpenTransition is { } pending)
                    {
                        ViewModel.DocumentName = currentCollaborationRoom?.Name ?? Path.GetFileNameWithoutExtension(fullPath);
                        fileOpenTransition = pending with { OpenGeneration = openGeneration };
                        activeFileOpenTransition = fileOpenTransition;
                        await CompleteFileOpenTransitionAsync(fileOpenTransition);
                    }
                    return;
                }
                ImageSource? existingCanvasPreview = await CaptureCurrentCanvasPreviewAsync();
                fileOpenTransition = PrepareFileOpenTransition(fullPath, transitionSource, existingCanvasPreview);
                ShowPage(MainPage.Canvas);
                StartFileOpenTransition(fileOpenTransition);
                await CompleteFileOpenTransitionAsync(fileOpenTransition);
                return;
            }

            // Cover the old scene with this target's own preview before disk/save work begins.
            fileOpenTransition = PrepareFileOpenTransition(fullPath, transitionSource);
            ViewModel.StatusText = $"Opening {Path.GetFileNameWithoutExtension(fullPath)}…";
            ShowPage(MainPage.Canvas);
            StartFileOpenTransition(fileOpenTransition);

            if (!await FlushCurrentDocumentAsync("fileSwitch"))
            {
                throw new IOException("The current drawing could not be saved before switching files.");
            }
            InvalidateCurrentDocumentCoverIfNeeded();

            bool isRoomBackingDocument = currentCollaborationRoom?.LocalDocumentPath is { } backingPath &&
                string.Equals(fullPath, backingPath, StringComparison.OrdinalIgnoreCase);
            if (canvasHost.IsCollaborationPage && !isRoomBackingDocument)
            {
                // Local files must never be loaded into a connected cloud room.
                currentCollaborationRoom = null;
                startupDocumentPath = null;
                collaborationPreviewDirty = false;
                CompleteActiveFileCover();
                ResetCurrentDocumentState();
                ViewModel.IsCanvasReady = false;
                fileLoadStarted = true;
                await canvasHost.NavigateToEditorAsync();
                if (isDisposed || openGeneration != documentOpenRequestGeneration) return;
            }

            DocumentFileContent fileContent = await DocumentFileAccess.ReadAsync(fullPath);
            string json = System.Text.Encoding.UTF8.GetString(fileContent.Content)
                .TrimStart('\uFEFF');
            ExcalidrawDocument document = ExcalidrawDocument.Parse(json);
            fileLoadStarted = true;
            await LoadDocumentIntoCanvasAsync(fullPath, document);

            currentDocumentPath = fullPath;
            currentDocumentBase = document;
            currentDocumentDiskVersion = fileContent.Version;
            ResetFileHistorySession();
            ResetPresentationSession();
            RefreshCanvasDrawingSettingsFromDocument();
            ViewModel.IsDirty = false;
            // A queued newer open still needs this file's save identity, but must not reveal this intermediate scene.
            if (openGeneration != documentOpenRequestGeneration) return;
            if (currentCollaborationRoom is null)
            {
                ViewModel.DocumentName = Path.GetFileNameWithoutExtension(fullPath);
                AddOrPromoteRecentDocument(fullPath);
                QueueMissingFileCovers();
                RefreshRecentDocumentNavigationItems();
            }
            else
            {
                ViewModel.DocumentName = currentCollaborationRoom.Name;
            }
            ViewModel.IsDirty = false;
            ViewModel.StatusText = "Document opened";
            UpdateEmptyStates();
            ShowPage(MainPage.Canvas);
            if (documentNavigationItems.TryGetValue(
                fullPath,
                out NavigationViewItem? requestedDocumentItem))
            {
                ShellNavigationView.SelectedItem = requestedDocumentItem;
            }
            await CompleteFileOpenTransitionAsync(fileOpenTransition);
        }
        catch
        {
            if (openGeneration == documentOpenRequestGeneration)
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
                        ShowPage(MainPage.FileHome);
                    }
                    else
                    {
                        if (currentDocumentPath is { } loadedPath)
                            ViewModel.DocumentName = currentCollaborationRoom?.Name ?? Path.GetFileNameWithoutExtension(loadedPath);
                        ShowPage(sourcePage);
                    }
                    SelectActiveDocumentNavigationItem();
                }
            }
            throw;
        }
        finally
        {
            documentTransitionGate.Release();
        }
    }

    private void UpdateEmptyStates()
    {
        HomeRecentEmptyText.Visibility = ViewModel.RecentDocuments.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        FileHomeEmptyState.Visibility = ViewModel.GroupDocuments.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void LoadDefaultLibraryDocuments()
    {
        try
        {
            Directory.CreateDirectory(defaultGroupPath);
            if (Directory.Exists(libraryRootPath))
            {
                foreach (string path in Directory
                    .EnumerateFiles(libraryRootPath, "*.excalidraw", SearchOption.AllDirectories)
                    .OrderBy(File.GetLastWriteTimeUtc))
                {
                    AddOrPromoteRecentDocument(path);
                }
            }

            RefreshRecentDocumentNavigationItems();
            UpdateEmptyStates();
        }
        catch (Exception exception)
        {
            ViewModel.StatusText = $"Library load failed: {exception.Message}";
        }
    }

    private void RefreshRecentDocumentNavigationItems()
    {
        ClearSidebarDragState();
        StopSidebarReorderAnimations();
        Dictionary<string, NavigationViewItem> existingGroups = new(groupNavigationItems, StringComparer.OrdinalIgnoreCase);
        groupNavigationItems.Clear();
        documentNavigationItems.Clear();
        IEnumerable<string> groupPaths = Directory
            .EnumerateDirectories(libraryRootPath, "*", SearchOption.TopDirectoryOnly)
            .OrderBy(path => string.Equals(
                path,
                defaultGroupPath,
                StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(Path.GetFileName, StringComparer.CurrentCultureIgnoreCase);
        NavigationViewItem[] groups = groupPaths
            .Select(groupPath => CreateGroupNavigationItem(groupPath, existingGroups)).ToArray();
        UpdateNavigationItems(MyFilesHeader.MenuItems, groups);

        MyFilesHeader.IsExpanded = groupNavigationItems.Count > 0;
        RefreshLinkedFolderNavigationItems();
        SetActiveGroup(activeGroupPath);
        SelectActiveDocumentNavigationItem();
    }

    private NavigationViewItem CreateGroupNavigationItem(
        string groupPath,
        Dictionary<string, NavigationViewItem> existingGroups)
    {
        SidebarGroupItem group = CreateSidebarGroup(groupPath);
        if (!existingGroups.TryGetValue(group.Path, out NavigationViewItem? item))
        {
            item = new NavigationViewItem
            {
                Content = group.DisplayName,
                DataContext = group,
                Tag = group,
                IsExpanded = IsPathInside(activeGroupPath, group.Path),
                Icon = new FontIcon { FontSize = 14, Glyph = "\uE8B7" },
                ContextFlyout = CreateGroupContextFlyout(group),
            };
            ConfigureGroupNavigationDrop(item);
        }
        groupNavigationItems[group.Path] = item;
        Dictionary<string, NavigationViewItem> existingDocuments = GetDocumentNavigationItems(item);
        List<NavigationViewItem> children = [];

        foreach (string childPath in Directory
            .EnumerateDirectories(group.Path, "*", SearchOption.TopDirectoryOnly)
            .OrderBy(Path.GetFileName, StringComparer.CurrentCultureIgnoreCase))
        {
            children.Add(CreateGroupNavigationItem(childPath, existingGroups));
        }

        foreach (SidebarDocumentItem document in SortGroupDocuments(
            ViewModel.RecentDocuments.Where(document => string.Equals(
                Path.GetDirectoryName(document.Path),
                group.Path,
                StringComparison.OrdinalIgnoreCase))))
        {
            NavigationViewItem documentItem = ReuseDocumentNavigationItem(document, existingDocuments);
            children.Add(documentItem);
            documentNavigationItems[document.Path] = documentItem;
        }

        UpdateNavigationItems(item.MenuItems, children);
        return item;
    }

    private static Dictionary<string, NavigationViewItem> GetDocumentNavigationItems(NavigationViewItem parent) =>
        parent.MenuItems.OfType<NavigationViewItem>()
            .Where(item => item.DataContext is SidebarDocumentItem)
            .ToDictionary(item => ((SidebarDocumentItem)item.DataContext).Path, StringComparer.OrdinalIgnoreCase);

    private static void UpdateNavigationItems(IList<object> items, IReadOnlyList<NavigationViewItem> desired)
    {
        HashSet<NavigationViewItem> retained = desired.ToHashSet();
        for (int index = items.Count - 1; index >= 0; index--)
        {
            if (items[index] is not NavigationViewItem row || !retained.Contains(row)) items.RemoveAt(index);
        }
        for (int index = 0; index < desired.Count; index++)
        {
            NavigationViewItem row = desired[index];
            if (index < items.Count && ReferenceEquals(items[index], row)) continue;
            if (items.Contains(row)) items.Remove(row);
            items.Insert(index, row);
        }
    }

    private NavigationViewItem ReuseDocumentNavigationItem(
        SidebarDocumentItem document,
        Dictionary<string, NavigationViewItem> existingDocuments)
    {
        if (!existingDocuments.TryGetValue(document.Path, out NavigationViewItem? item))
            return CreateDocumentNavigationItem(document);
        if (!ReferenceEquals(item.DataContext, document)) UpdateDocumentNavigationItem(item, document);
        else
        {
            ToolTipService.SetToolTip(item, document.DisplayLocation);
            // Move destinations may change while this row's drawing stays the same.
            item.ContextFlyout = CreateDocumentContextFlyout(document);
        }
        return item;
    }

    private void UpdateDocumentNavigationItem(NavigationViewItem item, SidebarDocumentItem document)
    {
        item.DataContext = document;
        item.Tag = document;
        if (item.Content is Grid surface && surface.Children.FirstOrDefault() is TextBlock label)
            label.Text = document.DisplayName;
        ToolTipService.SetToolTip(item, document.DisplayLocation);
        item.ContextFlyout = CreateDocumentContextFlyout(document);
    }

    private void RenameDocumentNavigationItem(string previousPath, string destination)
    {
        SidebarDocumentItem? document = ViewModel.RecentDocuments.FirstOrDefault(item =>
            string.Equals(item.Path, destination, StringComparison.OrdinalIgnoreCase));
        if (document is null || !documentNavigationItems.Remove(previousPath, out NavigationViewItem? item)) return;
        UpdateDocumentNavigationItem(item, document);
        documentNavigationItems[destination] = item;

        string? directory = Path.GetDirectoryName(destination);
        NavigationViewItem? parent = directory is null ? null :
            groupNavigationItems.GetValueOrDefault(directory) ?? FindLinkedFolderNavigationItem(directory);
        if (parent is null || !parent.MenuItems.Contains(item)) return;
        SidebarDocumentItem[] ordered = SortGroupDocuments(ViewModel.RecentDocuments.Where(candidate =>
            string.Equals(Path.GetDirectoryName(candidate.Path), directory, StringComparison.OrdinalIgnoreCase))).ToArray();
        int firstFile = parent.MenuItems.ToList().FindIndex(child =>
            child is NavigationViewItem { DataContext: SidebarDocumentItem });
        int destinationIndex = firstFile + Array.IndexOf(ordered, document);
        if (parent.MenuItems.IndexOf(item) == destinationIndex) return;
        // Move the renamed row itself so sorting does not detach all of its siblings.
        object? selected = ShellNavigationView.SelectedItem;
        if (ReferenceEquals(selected, item))
        {
            // Keep the active row attached; move surrounding rows past it instead.
            while (parent.MenuItems.IndexOf(item) != destinationIndex)
            {
                int currentIndex = parent.MenuItems.IndexOf(item);
                bool movingDown = currentIndex < destinationIndex;
                object sibling = parent.MenuItems[currentIndex + (movingDown ? 1 : -1)];
                parent.MenuItems.Remove(sibling);
                parent.MenuItems.Insert(currentIndex, sibling);
            }
            return;
        }
        parent.MenuItems.Remove(item);
        parent.MenuItems.Insert(destinationIndex, item);
        if (selected is not null) ShellNavigationView.SelectedItem = selected;
    }

    private SidebarGroupItem CreateSidebarGroup(string groupPath)
    {
        string fullPath = Path.GetFullPath(groupPath);
        return new SidebarGroupItem(
            Path.GetFileName(fullPath),
            fullPath,
            string.Equals(fullPath, defaultGroupPath, StringComparison.OrdinalIgnoreCase));
    }

    private NavigationViewItem CreateDocumentNavigationItem(SidebarDocumentItem document)
    {
        Grid dragSurface = new()
        {
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        dragSurface.Children.Add(new TextBlock
        {
            Text = document.DisplayName,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        });
        NavigationViewItem item = new()
        {
            Content = dragSurface,
            DataContext = document,
            Tag = document,
            Icon = new FontIcon
            {
                FontSize = 14,
                Glyph = "\uE8A5",
            },
        };
        ToolTipService.SetToolTip(item, document.DisplayLocation);
        item.ContextFlyout = CreateDocumentContextFlyout(document);
        ConfigureDocumentNavigationDrag(item, dragSurface);
        return item;
    }

    private void SetActiveGroup(string groupPath)
    {
        string fullPath = Path.GetFullPath(groupPath);
        if (!Directory.Exists(fullPath) || (!libraryWorkspace.IsInLibrary(fullPath) && FindLinkedFolderRoot(fullPath) is null))
        {
            fullPath = defaultGroupPath;
        }

        activeGroupPath = fullPath;
        FileHomeTitleText.Text = Path.GetFileName(activeGroupPath);
        RefreshLinkedFolderButton.Visibility = FindLinkedFolderRoot(fullPath) is not null ? Visibility.Visible : Visibility.Collapsed;
        ViewModel.SetGroupDocuments(SortGroupDocuments(
            ViewModel.RecentDocuments.Where(document => string.Equals(
                Path.GetDirectoryName(document.Path),
                activeGroupPath,
                StringComparison.OrdinalIgnoreCase))));
        UpdateEmptyStates();
    }

    private IEnumerable<SidebarDocumentItem> SortGroupDocuments(
        IEnumerable<SidebarDocumentItem> documents)
    {
        return SettingsViewControl.Preferences.FileSortField switch
        {
            "name" => documents
                .OrderBy(document => document.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                .ThenByDescending(document => File.GetLastWriteTimeUtc(document.Path)),
            "rank" => documents
                .OrderBy(document => SettingsViewControl.Preferences.FileRanks.TryGetValue(
                    Path.GetFullPath(document.Path),
                    out long rank) ? rank : long.MaxValue)
                .ThenByDescending(document => File.GetLastWriteTimeUtc(document.Path))
                .ThenBy(document => document.DisplayName, StringComparer.CurrentCultureIgnoreCase),
            _ => documents
                .OrderByDescending(document => File.GetLastWriteTimeUtc(document.Path))
                .ThenBy(document => document.DisplayName, StringComparer.CurrentCultureIgnoreCase),
        };
    }

    private void SelectActiveDocumentNavigationItem()
    {
        if (currentDocumentPath is not null &&
            documentNavigationItems.TryGetValue(currentDocumentPath, out NavigationViewItem? item))
        {
            ShellNavigationView.SelectedItem = item;
        }
    }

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
        ViewModel.AddOrPromoteRecentDocument(path, GetDocumentDisplayLocation(path));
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
        string documentDirectory = Path.GetDirectoryName(Path.GetFullPath(path)) ?? string.Empty;
        string? libraryRoot = Directory.GetParent(defaultGroupPath)?.FullName;
        if (libraryRoot is not null && IsPathInside(documentDirectory, libraryRoot))
        {
            return JoinDisplayPath(libraryRoot, documentDirectory);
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

internal sealed record SidebarGroupItem(string DisplayName, string Path, bool IsDefault);
