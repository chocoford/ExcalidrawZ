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

        FrameworkElement? invokedContainer = args.InvokedItemContainer as FrameworkElement;
        SidebarDocumentItem? document =
            (args.InvokedItemContainer as NavigationViewItem)?.Tag as SidebarDocumentItem ??
            args.InvokedItem as SidebarDocumentItem ??
            invokedContainer?.DataContext as SidebarDocumentItem;
        if (document is not null)
        {
            await OpenSidebarDocumentAsync(document);
            return;
        }

        SidebarGroupItem? group =
            (args.InvokedItemContainer as NavigationViewItem)?.Tag as SidebarGroupItem ??
            args.InvokedItem as SidebarGroupItem ??
            invokedContainer?.DataContext as SidebarGroupItem;
        if (group is not null)
        {
            if (currentPage == MainPage.Canvas &&
                !await FlushCurrentDocumentAsync("openGroup"))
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
            (args.InvokedItemContainer as NavigationViewItem)?.Tag as SidebarLinkedFolderItem ??
            args.InvokedItem as SidebarLinkedFolderItem ??
            invokedContainer?.DataContext as SidebarLinkedFolderItem;
        if (linkedFolder is not null)
        {
            await OpenLinkedFolderAsync(linkedFolder.Path);
            return;
        }

        string? tag = (args.InvokedItemContainer as NavigationViewItem)?.Tag?.ToString();
        if (currentPage == MainPage.Canvas &&
            tag is "Home" or "Collaboration" or "FileHome" &&
            !await FlushCurrentDocumentAsync("sidebarNavigation"))
        {
            SelectActiveDocumentNavigationItem();
            return;
        }
        if (currentPage == MainPage.Canvas &&
            tag is "Home" or "Collaboration" or "FileHome")
        {
            InvalidateCurrentDocumentCoverIfNeeded();
        }

        switch (tag)
        {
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
            IsChecked = SettingsViewControl.Preferences.FileSortField == field,
        };
        item.Click += (_, _) => ApplyFileSort(field);
        return item;
    }

    private void ApplyFileSort(string field)
    {
        string normalized = ExcalidrawZ.Domain.Preferences.AppPreferences
            .NormalizeFileSortField(field);
        if (SettingsViewControl.Preferences.FileSortField == normalized)
        {
            return;
        }

        SettingsViewControl.SetFileSortField(normalized);
        RefreshRecentDocumentNavigationItems();
        ViewModel.StatusText = normalized == "name"
            ? "Files sorted by name."
            : "Files sorted by update time.";
    }

    private async void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        await OpenSettingsAsync();
    }

    private async Task OpenSettingsAsync()
    {
        if (currentPage == MainPage.Canvas &&
            !await FlushCurrentDocumentAsync("openSettings"))
        {
            SelectActiveDocumentNavigationItem();
            return;
        }

        if (currentPage != MainPage.Settings)
        {
            settingsReturnPage = currentPage;
        }
        SettingsViewControl.ResetNavigation();
        ViewModel.StatusText = "Settings";
        ShowPage(MainPage.Settings, PageTransitionDirection.Forward);
    }

    private async void TitleBarBackButton_Click(object sender, RoutedEventArgs e)
    {
        switch (currentPage)
        {
            case MainPage.Canvas:
                TitleBarBackButton.IsEnabled = false;
                if (!await FlushCurrentDocumentAsync("canvasBack"))
                {
                    TitleBarBackButton.IsEnabled = true;
                    return;
                }
                InvalidateCurrentDocumentCoverIfNeeded();
                if (currentCollaborationRoom is not null)
                {
                    startupDocumentPath = null;
                    collaborationPreviewDirty = false;
                    ResetCurrentDocumentState();
                    currentCollaborationRoom = null;
                    ViewModel.StatusText = "Collaboration";
                    ShowPage(MainPage.Collaboration, PageTransitionDirection.Backward);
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
                ViewModel.StatusText = Path.GetFileName(activeGroupPath);
                ShowPage(MainPage.FileHome, PageTransitionDirection.Backward);
                break;
            case MainPage.FileHome:
                ViewModel.StatusText = "Home";
                ShowPage(MainPage.Home, PageTransitionDirection.Backward);
                break;
            case MainPage.Settings:
                if (SettingsViewControl.TryGoBack())
                {
                    ViewModel.StatusText = "Settings";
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
        ++linkedFolderNavigationGeneration;
        MainPage previousPage = currentPage;
        if (page != MainPage.Canvas) HideCollaborationLoading();
        if (previousPage == MainPage.Canvas && page != MainPage.Canvas) InvalidateCurrentDocumentCoverIfNeeded();
        currentPage = page;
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

        bool canNavigateBack = page is MainPage.FileHome or MainPage.Canvas or MainPage.Settings;
        TitleBarBackButton.IsEnabled = canNavigateBack;
        CollaborationEntranceStoryboard.Stop();
        if (page == MainPage.Collaboration)
        {
            UpdateCollaborationActionsState();
            CollaborationEntranceStoryboard.Begin();
        }

        ShellNavigationView.SelectedItem = page switch
        {
            MainPage.Home => HomeNavigationItem,
            MainPage.FileHome when FindLinkedFolderNavigationItem(activeGroupPath) is { } folderItem => folderItem,
            MainPage.FileHome when groupNavigationItems.TryGetValue(
                activeGroupPath,
                out NavigationViewItem? groupItem) => groupItem,
            MainPage.FileHome => MyFilesHeader,
            MainPage.Canvas when currentDocumentPath is not null &&
                documentNavigationItems.TryGetValue(
                    currentDocumentPath,
                out NavigationViewItem? documentItem) => documentItem,
            MainPage.Canvas when currentCollaborationRoom is not null => CollaborationNavigationItem,
            MainPage.Canvas when currentDocumentPath is not null &&
                FindLinkedFolderNavigationItem(Path.GetDirectoryName(currentDocumentPath)!) is { } localItem => localItem,
            MainPage.Canvas when groupNavigationItems.TryGetValue(
                activeGroupPath,
                out NavigationViewItem? activeGroupItem) => activeGroupItem,
            MainPage.Canvas => MyFilesHeader,
            MainPage.Collaboration => CollaborationNavigationItem,
            _ => ShellNavigationView.SelectedItem,
        };

        if (page is MainPage.Home or MainPage.FileHome or MainPage.Collaboration)
        {
            QueueMissingFileCovers();
        }
    }
}
