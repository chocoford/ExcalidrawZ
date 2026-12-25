using ExcalidrawZ.App.ViewModels;
using ExcalidrawZ.App.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private void ShellNavigationView_PaneClosing(
        NavigationView sender,
        NavigationViewPaneClosingEventArgs args)
    {
        isNavigationPaneTransitioning = true;
        ClearSidebarDragState();
    }

    private void ShellNavigationView_PaneClosed(NavigationView sender, object args)
    {
        isNavigationPaneTransitioning = false;
        UpdateSidebarUpdateVisibility();
        appliedCanvasToolbarLayout = null;
        QueueCanvasToolbarLayout();
    }

    private void ShellNavigationView_PaneOpened(NavigationView sender, object args) => UpdateSidebarUpdateVisibility();

    private async void ShellNavigationView_ItemInvoked(
        NavigationView sender,
        NavigationViewItemInvokedEventArgs args)
    {
        if (isSavingDrawingDeparture || isApplyingCloudRefresh) { UpdateSidebarSelection(); return; }
        ++linkedFolderNavigationGeneration;
        if (args.IsSettingsInvoked)
        {
            await OpenSettingsAsync();
            return;
        }

        await InvokeSidebarItemAsync(args.InvokedItemContainer as NavigationViewItem, args.InvokedItem);
    }

    private async void SidebarNavigationItem_RowInvoked(object? sender, EventArgs args)
    {
        if (isSavingDrawingDeparture || isApplyingCloudRefresh) { UpdateSidebarSelection(); return; }
        ++linkedFolderNavigationGeneration;
        await InvokeSidebarItemAsync(sender as NavigationViewItem);
    }

    private async Task InvokeSidebarItemAsync(NavigationViewItem? item, object? invokedItem = null)
    {
        if (ReferenceEquals(item, TrashNavigationItem)) { await ShowLibraryTrashAsync(); return; }
        if (item?.Tag is LibraryTrashCard deleted)
        {
            await RunMenuActionAsync(AppText.Get("RecentlyDeleted"), () => OpenTrashDrawingAsync(deleted.Item.Id));
            return;
        }
        FrameworkElement? invokedContainer = item;
        SidebarDocumentItem? document =
            item?.Tag as SidebarDocumentItem ??
            invokedItem as SidebarDocumentItem ??
            invokedContainer?.DataContext as SidebarDocumentItem;
        if (document is not null)
        {
            await OpenSidebarDocumentAsync(document);
            return;
        }

        SidebarGroupItem? group =
            item?.Tag as SidebarGroupItem ??
            invokedItem as SidebarGroupItem ??
            invokedContainer?.DataContext as SidebarGroupItem;
        if (group is not null)
        {
            if (currentPage == MainPage.Canvas &&
                !await LeaveCanvasAsync())
            {
                SelectActiveDocumentNavigationItem();
                return;
            }

            SetActiveGroup(group.Path);
            ViewModel.StatusText = group.DisplayName;
            await ShowFileReturnPageAsync(MainPage.FileHome);
            return;
        }

        SidebarLinkedFolderItem? linkedFolder =
            item?.Tag as SidebarLinkedFolderItem ??
            invokedItem as SidebarLinkedFolderItem ??
            invokedContainer?.DataContext as SidebarLinkedFolderItem;
        if (linkedFolder is not null)
        {
            await OpenLinkedFolderAsync(linkedFolder.Path, expandSidebarFolder: false);
            return;
        }

        string? tag = item?.Tag?.ToString();
        if (currentPage == MainPage.Canvas &&
            tag is "Home" or "Collaboration" or "FileHome" or "Temporary" &&
            !await LeaveCanvasAsync())
        {
            SelectActiveDocumentNavigationItem();
            return;
        }

        switch (tag)
        {
            case "Temporary":
                PrepareTemporaryFileHome();
                await ShowFileReturnPageAsync(MainPage.FileHome);
                break;
            case "Home":
                await ShowFileReturnPageAsync(MainPage.Home);
                break;
            case "Collaboration":
                await ShowFileReturnPageAsync(MainPage.Collaboration);
                break;
            case "FileHome":
                HomeSearchBox.Text = string.Empty;
                UpdateEmptyStates();
                await ShowFileReturnPageAsync(MainPage.FileHome);
                break;
        }
    }

    private async void NewGroupButton_Click(object sender, RoutedEventArgs e)
    {
        await ShowCreateGroupDialogAsync(libraryRootPath);
    }

    private void CollaborationNameTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateCollaborationActionsState();
        if (!string.IsNullOrWhiteSpace(CollaborationNameTextBox.Text))
        {
            CollaborationStatusBar.IsOpen = false;
        }
        SaveCollaborationProfile();
    }

    private void SortButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement target)
        {
            return;
        }

        MenuFlyout flyout = new();
        flyout.Items.Add(CreateFileSortMenuItem("Name", "name"));
        flyout.Items.Add(CreateFileSortMenuItem("Updated at", "updatedAt"));
        flyout.ShowAt(target);
    }

    private ToggleMenuFlyoutItem CreateFileSortMenuItem(string text, string field)
    {
        ToggleMenuFlyoutItem item = new()
        {
            Text = text,
            IsChecked = preferencesService.Preferences.FileSortField == field,
        };
        item.Click += (_, _) => ApplyFileSort(field);
        return item;
    }

    private void ApplyFileSort(string field)
    {
        string normalized = ExcalidrawZ.Domain.Preferences.AppPreferences
            .NormalizeFileSortField(field);
        if (preferencesService.Preferences.FileSortField == normalized)
        {
            return;
        }

        preferencesService.SetFileSortField(normalized);
        RefreshRecentDocumentNavigationItems();
        ViewModel.StatusText = normalized == "name"
            ? AppText.Get("FilesSortedByName_4f0369e")
            : AppText.Get("FilesSortedByUpdateTime_22e3937");
    }

    private async void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        // The checked state represents the current page, including while a
        // drawing is being saved or if opening Settings cannot complete.
        UpdateSidebarSelection();
        await OpenSettingsAsync();
    }

    private void SidebarPaneFooter_Loaded(object sender, RoutedEventArgs e) =>
        Views.SidebarNavigation.AlignFooterInsets(ShellNavigationView, SidebarPaneFooter);

    private void SidebarPaneFooter_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (SidebarPaneFooter.IsLoaded) Views.SidebarNavigation.AlignFooterInsets(ShellNavigationView, SidebarPaneFooter);
    }

    private async Task OpenSettingsAsync()
    {
        if (isSavingDrawingDeparture || isApplyingCloudRefresh) return;
        if (currentPage == MainPage.Canvas &&
            !await FlushBeforeLeavingDrawingAsync())
        {
            SelectActiveDocumentNavigationItem();
            return;
        }

        if (currentPage != MainPage.Settings)
        {
            settingsReturnPage = currentPage;
        }
        SettingsViewControl.ResetNavigation();
        ViewModel.StatusText = AppText.Get("Settings");
        ShowPage(MainPage.Settings, PageTransitionDirection.Forward);
    }

    private async void TitleBarBackButton_Click(object sender, RoutedEventArgs e) => await NavigateBackAsync();

    private async Task NavigateBackAsync()
    {
        switch (currentPage)
        {
            case MainPage.Canvas:
                TitleBarBackButton.IsEnabled = false;
                try
                {
                    await NavigateBackFromCanvasAsync();
                }
                finally
                {
                    if (!isDisposed && currentPage == MainPage.Canvas) TitleBarBackButton.IsEnabled = true;
                }
                break;
            case MainPage.Trash:
                ShowPage(MainPage.Home, PageTransitionDirection.Backward);
                break;
            case MainPage.FileHome:
                ViewModel.StatusText = AppText.Get("Home");
                ShowPage(MainPage.Home, PageTransitionDirection.Backward);
                break;
            case MainPage.Settings:
                if (SettingsViewControl.TryGoBack())
                {
                    ViewModel.StatusText = AppText.Get("Settings");
                    break;
                }
                ShowPage(settingsReturnPage, PageTransitionDirection.Backward);
                break;
        }
    }

    private async Task NavigateBackFromCanvasAsync()
    {
        if (!await LeaveCanvasAsync()) return;
        if (CurrentDeletedDrawing is not null ||
            startupDocumentPath is { } pendingPath && IsPathInside(pendingPath, libraryCatalog.TrashPath))
        {
            startupDocumentPath = null;
            await ShowFileReturnPageAsync(trashPage.Cards.Count == 0 ? MainPage.Home : MainPage.Trash);
            return;
        }
        if (currentCollaborationRoom is not null)
        {
            startupDocumentPath = null;
            ViewModel.StatusText = AppText.Get("Collaboration");
            await ShowFileReturnPageAsync(MainPage.Collaboration);
            return;
        }
        if (currentDocumentPath is { } path)
        {
            if (!IsDrawingVisible(path)) { await ShowFileReturnPageAsync(MainPage.Home); return; }
            if (temporaryDocuments.Contains(path))
            {
                PrepareTemporaryFileHome();
                await ShowFileReturnPageAsync(MainPage.FileHome);
                return;
            }
            if (libraryWorkspace.IsInLibrary(path))
            {
                SetActiveGroup(Path.GetDirectoryName(path) ?? defaultGroupPath);
            }
            else if (FindLinkedFolderRoot(path) is not null)
            {
                await OpenLinkedFolderAsync(Path.GetDirectoryName(path)!, flushCanvas: false, useIndexedContents: true);
                return;
            }
        }
        if (!ShowsMyFiles && libraryWorkspace.IsInLibrary(activeGroupPath))
        {
            await ShowFileReturnPageAsync(MainPage.Home);
            return;
        }
        ViewModel.StatusText = GetGroupDisplayName(activeGroupPath);
        await ShowFileReturnPageAsync(MainPage.FileHome);
    }

    private async Task<bool> LeaveCanvasAsync()
    {
        if (isSavingDrawingDeparture || isApplyingCloudRefresh) return false;
        long navigation = linkedFolderNavigationGeneration;
        long openIntent = documentOpenIntentGeneration;
        if (!await PrepareCanvasExitAsync() ||
            !await FlushBeforeLeavingDrawingAsync() || isDisposed ||
            currentPage != MainPage.Canvas || navigation != linkedFolderNavigationGeneration ||
            openIntent != documentOpenIntentGeneration)
        {
            return false;
        }
        InvalidateCurrentDocumentCoverIfNeeded();
        return true;
    }

    private async Task<bool> PrepareCanvasExitAsync()
    {
        if (isDisposed || currentPage != MainPage.Canvas) return !isDisposed;

        long navigation = linkedFolderNavigationGeneration;
        long openIntent = documentOpenIntentGeneration;
        if (isTrailingSidebarOpen) CloseTrailingSidebar();
        if (trailingSidebarTransition is { } transition)
        {
            // Match the existing dismissal animation, even if rendering pauses while minimized.
            TimeSpan remaining = transition.Duration - trailingSidebarAnimationClock.Elapsed;
            if (remaining > TimeSpan.Zero) await Task.Delay(remaining);
        }

        return !isDisposed && currentPage == MainPage.Canvas &&
            navigation == linkedFolderNavigationGeneration && openIntent == documentOpenIntentGeneration;
    }

    private void ShowPage(
        MainPage page,
        PageTransitionDirection direction = PageTransitionDirection.Automatic,
        FileReturnTransition? fileReturn = null)
    {
        if (page == MainPage.Canvas && currentDocumentPath is { } changedPath && administrationChangedDocuments.Remove(changedPath))
        { _ = RunMenuActionAsync(AppText.Get("RefreshDrawing_0db7cc9"), () => OpenDocumentAsync(changedPath, forceReload: true)); return; }
        StopFileReturnTransition();
        ++linkedFolderNavigationGeneration;
        MainPage previousPage = currentPage;
        if (page != MainPage.Canvas) HideCollaborationLoading();
        if (previousPage == MainPage.Canvas && page != MainPage.Canvas) InvalidateCurrentDocumentCoverIfNeeded();
        currentPage = page;
        UpdateTrashDrawingInputGuard();
        UpdateCloudEditorPath();
        if (page == MainPage.Home && previousPage != MainPage.Home)
            foreach (var session in cloudSyncSessions.Values) session.NextWorkspaceSync = DateTimeOffset.MinValue;
        UpdateCloudBrowsePriority();
        UpdateDrawingCreationVisibility();
        if (page is not (MainPage.Canvas or MainPage.Settings) && isTrailingSidebarOpen)
        {
            CloseTrailingSidebar();
        }
        else if (page != MainPage.Canvas && trailingSidebarTransition is not null)
        {
            CompleteTrailingSidebarAnimation();
        }
        QueueCloudStatusRefresh();
        UpdateWindowHeader();
        UpdateWindowMenuState();
        if (page != MainPage.Home) HomeSearchBox.IsSuggestionListOpen = false;
        PreparePageVisibility(previousPage, page);
        if (page == MainPage.Canvas)
        {
            appliedCanvasToolbarLayout = null;
            QueueCanvasToolbarLayout();
            if (IsPresentationVisible) QueuePresentationRefresh();
        }
        else InvalidatePresentation(delayed: true);
        if (previousPage != page && direction != PageTransitionDirection.None)
        {
            BeginPageTransition(previousPage, page, direction);
        }
        else
        {
            ++pageTransitionGeneration;
            CompletePageVisibility(page);
            if (fileReturn is not null) StartFileReturnTransition(fileReturn);
        }

        bool canNavigateBack = page is MainPage.FileHome or MainPage.Canvas or MainPage.Settings or MainPage.Trash;
        TitleBarBackButton.IsEnabled = canNavigateBack;
        CollaborationEntranceStoryboard.Stop();
        if (page == MainPage.Collaboration)
        {
            UpdateCollaborationActionsState();
            CollaborationEntranceStoryboard.Begin();
        }

        UpdateSidebarSelection();

        if (page is MainPage.Home or MainPage.FileHome or MainPage.Collaboration)
        {
            QueueMissingFileCovers();
        }
    }

    private void UpdateSidebarSelection()
    {
        string? canvasPath = SidebarCanvasDocumentPath;
        object? selected = currentPage switch
        {
            MainPage.Settings => null,
            MainPage.Home => HomeNavigationItem,
            MainPage.Trash => TrashNavigationItem,
            MainPage.FileHome when isTemporaryFileHome => TemporaryFilesHeader,
            MainPage.FileHome when FindLinkedFolderNavigationItem(activeGroupPath) is { } folderItem => folderItem,
            MainPage.FileHome when groupNavigationItems.TryGetValue(
                activeGroupPath,
                out NavigationViewItem? groupItem) => groupItem,
            MainPage.FileHome => MyFilesHeader,
            MainPage.Canvas when canvasPath is not null && TrashCardForPath(canvasPath) is { } deleted =>
                trashNavigationRows.GetValueOrDefault(deleted.Item.Id) ?? TrashNavigationItem,
            // Preparing the first canvas does not activate the default working directory.
            MainPage.Canvas when canvasPath is null && currentCollaborationRoom is null => HomeNavigationItem,
            MainPage.Canvas when canvasPath is not null &&
                documentNavigationItems.TryGetValue(canvasPath, out NavigationViewItem? documentItem) => documentItem,
            MainPage.Canvas when currentCollaborationRoom is not null => CollaborationNavigationItem,
            MainPage.Canvas when canvasPath is not null && Path.GetDirectoryName(canvasPath) is { } canvasFolderPath &&
                (FindLinkedFolderNavigationItem(canvasFolderPath) ?? groupNavigationItems.GetValueOrDefault(canvasFolderPath)) is { } canvasFolderItem => canvasFolderItem,
            MainPage.Canvas when groupNavigationItems.TryGetValue(
                activeGroupPath,
                out NavigationViewItem? activeGroupItem) => activeGroupItem,
            MainPage.Canvas => MyFilesHeader,
            MainPage.Collaboration => CollaborationNavigationItem,
            _ => ShellNavigationView.SelectedItem,
        };
        sidebarPageSelection.SelectPage(selected, currentPage == MainPage.Settings);
    }
}
