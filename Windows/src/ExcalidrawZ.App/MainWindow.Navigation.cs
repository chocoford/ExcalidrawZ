using ExcalidrawZ.App.ViewModels;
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
        appliedCanvasToolbarLayout = null;
        QueueCanvasToolbarLayout();
    }

    private async void ShellNavigationView_ItemInvoked(
        NavigationView sender,
        NavigationViewItemInvokedEventArgs args)
    {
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
        ++linkedFolderNavigationGeneration;
        await InvokeSidebarItemAsync(sender as NavigationViewItem);
    }

    private async Task InvokeSidebarItemAsync(NavigationViewItem? item, object? invokedItem = null)
    {
        if (ReferenceEquals(item, TrashNavigationItem)) { await ShowLibraryTrashAsync(); return; }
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
                !await FlushCurrentDocumentAsync(recoverMissing: true, allowDiscard: true))
            {
                SelectActiveDocumentNavigationItem();
                return;
            }
            if (currentPage == MainPage.Canvas)
            {
                InvalidateCurrentDocumentCoverIfNeeded();
            }

            SetActiveGroup(group.Path);
            ViewModel.StatusText = group.DisplayName;
            ShowPage(MainPage.FileHome);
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
            !await FlushCurrentDocumentAsync(recoverMissing: true, allowDiscard: true))
        {
            SelectActiveDocumentNavigationItem();
            return;
        }
        if (currentPage == MainPage.Canvas &&
            tag is "Home" or "Collaboration" or "FileHome" or "Temporary")
        {
            InvalidateCurrentDocumentCoverIfNeeded();
        }

        switch (tag)
        {
            case "Temporary":
                ShowTemporaryFileHome();
                break;
            case "Home":
                ShowPage(MainPage.Home);
                break;
            case "Collaboration":
                ShowPage(MainPage.Collaboration);
                break;
            case "FileHome":
                HomeSearchBox.Text = string.Empty;
                UpdateEmptyStates();
                ShowPage(MainPage.FileHome);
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
        if (currentPage == MainPage.Canvas &&
            !await FlushCurrentDocumentAsync(recoverMissing: true, allowDiscard: true))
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
                if (!await FlushCurrentDocumentAsync(recoverMissing: true, allowDiscard: true))
                {
                    TitleBarBackButton.IsEnabled = true;
                    return;
                }
                InvalidateCurrentDocumentCoverIfNeeded();
                if (currentCollaborationRoom is not null)
                {
                    startupDocumentPath = null;
                    ViewModel.StatusText = AppText.Get("Collaboration");
                    ShowPage(MainPage.Collaboration, PageTransitionDirection.Backward);
                    break;
                }
                if (currentDocumentPath is { } temporary && temporaryDocuments.Contains(temporary))
                {
                    ShowTemporaryFileHome(PageTransitionDirection.Backward);
                    break;
                }
                if (currentDocumentPath is not null && libraryWorkspace.IsInLibrary(currentDocumentPath))
                {
                    SetActiveGroup(Path.GetDirectoryName(currentDocumentPath) ?? defaultGroupPath);
                }
                else if (currentDocumentPath is not null && FindLinkedFolderRoot(currentDocumentPath) is not null)
                {
                    await OpenLinkedFolderAsync(Path.GetDirectoryName(currentDocumentPath)!, flushCanvas: false,
                        direction: PageTransitionDirection.Backward);
                    if (currentPage == MainPage.Canvas) TitleBarBackButton.IsEnabled = true;
                    break;
                }
                ViewModel.StatusText = GetGroupDisplayName(activeGroupPath);
                ShowPage(MainPage.FileHome, PageTransitionDirection.Backward);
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

    private void ShowPage(
        MainPage page,
        PageTransitionDirection direction = PageTransitionDirection.Automatic)
    {
        if (page == MainPage.Canvas && currentDocumentPath is { } changedPath && administrationChangedDocuments.Remove(changedPath))
        { _ = RunMenuActionAsync(AppText.Get("RefreshDrawing_0db7cc9"), () => OpenDocumentAsync(changedPath, forceReload: true)); return; }
        ++linkedFolderNavigationGeneration;
        MainPage previousPage = currentPage;
        if (page != MainPage.Canvas) HideCollaborationLoading();
        if (previousPage == MainPage.Canvas && page != MainPage.Canvas) InvalidateCurrentDocumentCoverIfNeeded();
        currentPage = page;
        QueueCloudStatusRefresh();
        UpdateWindowHeader();
        UpdateWindowMenuState();
        if (page != MainPage.Home) HomeSearchBox.IsSuggestionListOpen = false;
        if (page != MainPage.Canvas) CompleteTrailingSidebarAnimation();
        PreparePageVisibility(previousPage, page);
        if (page == MainPage.Canvas)
        {
            appliedCanvasToolbarLayout = null;
            QueueCanvasToolbarLayout();
            if (IsPresentationVisible) QueuePresentationRefresh();
        }
        else InvalidatePresentation(delayed: true);
        if (previousPage != page)
        {
            BeginPageTransition(previousPage, page, direction);
        }
        else
        {
            CompletePageVisibility(page);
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
