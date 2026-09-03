using ExcalidrawZ.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private async void ShellNavigationView_ItemInvoked(
        NavigationView sender,
        NavigationViewItemInvokedEventArgs args)
    {
        if (args.IsSettingsInvoked)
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
            ViewModel.StatusText = "Settings";
            ShowPage(MainPage.Settings);
            return;
        }

        FrameworkElement? invokedContainer = args.InvokedItemContainer as FrameworkElement;
        SidebarDocumentItem? document =
            (args.InvokedItemContainer as NavigationViewItem)?.Tag as SidebarDocumentItem ??
            args.InvokedItem as SidebarDocumentItem ??
            invokedContainer?.DataContext as SidebarDocumentItem;
        if (document is not null)
        {
            try
            {
                await OpenDocumentAsync(document.Path);
            }
            catch (Exception exception)
            {
                ViewModel.StatusText = $"Open failed: {exception.Message}";
            }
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

        SidebarLinkedFolderItem? linkedFolder = args.InvokedItem as SidebarLinkedFolderItem ??
            invokedContainer?.DataContext as SidebarLinkedFolderItem;
        if (linkedFolder is not null)
        {
            ViewModel.StatusText = $"Linked folder: {linkedFolder.DisplayName}";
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
                ViewModel.FilterDocuments();
                UpdateEmptyStates();
                ShowPage(MainPage.FileHome);
                break;
        }
    }

    private void HomeSearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        ViewModel.FilterDocuments(sender.Text);
        UpdateEmptyStates();
    }

    private async void NewGroupButton_Click(object sender, RoutedEventArgs e)
    {
        await ShowCreateGroupDialogAsync(libraryRootPath);
    }

    private void CollaborationNameTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        bool hasDisplayName = !string.IsNullOrWhiteSpace(CollaborationNameTextBox.Text);
        CreateRoomButton.IsEnabled = hasDisplayName;
        JoinRoomButton.IsEnabled = hasDisplayName;
        if (hasDisplayName)
        {
            CollaborationStatusBar.IsOpen = false;
        }
        SaveCollaborationProfile();
    }

    private void SortButton_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.StatusText = "Files are sorted by most recently opened.";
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
                    ResetCurrentDocumentState();
                    currentCollaborationRoom = null;
                    ViewModel.StatusText = "Collaboration";
                    ShowPage(MainPage.Collaboration);
                    break;
                }
                if (currentDocumentPath is not null && libraryWorkspace.IsInLibrary(currentDocumentPath))
                {
                    SetActiveGroup(Path.GetDirectoryName(currentDocumentPath) ?? defaultGroupPath);
                }
                ViewModel.StatusText = Path.GetFileName(activeGroupPath);
                ShowPage(MainPage.FileHome);
                break;
            case MainPage.FileHome:
                ViewModel.StatusText = "Home";
                ShowPage(MainPage.Home);
                break;
            case MainPage.Settings:
                ShowPage(settingsReturnPage);
                break;
        }
    }

    private void ShowPage(MainPage page)
    {
        currentPage = page;
        HomePage.Visibility = page == MainPage.Home ? Visibility.Visible : Visibility.Collapsed;
        FileHomePage.Visibility = page == MainPage.FileHome ? Visibility.Visible : Visibility.Collapsed;
        CollaborationPage.Visibility = page == MainPage.Collaboration
            ? Visibility.Visible
            : Visibility.Collapsed;
        SettingsViewControl.Visibility = page == MainPage.Settings
            ? Visibility.Visible
            : Visibility.Collapsed;
        bool isCanvasPage = page == MainPage.Canvas;
        CanvasPage.Opacity = isCanvasPage ? 1 : 0;
        CanvasPage.IsHitTestVisible = isCanvasPage;
        CanvasToolbar.Visibility = page == MainPage.Canvas ? Visibility.Visible : Visibility.Collapsed;
        bool canNavigateBack = page is MainPage.FileHome or MainPage.Canvas or MainPage.Settings;
        TitleBarBackButton.IsEnabled = canNavigateBack;
        CollaborationEntranceStoryboard.Stop();
        if (page == MainPage.Collaboration)
        {
            CollaborationEntranceStoryboard.Begin();
        }

        ShellNavigationView.SelectedItem = page switch
        {
            MainPage.Home => HomeNavigationItem,
            MainPage.FileHome when groupNavigationItems.TryGetValue(
                activeGroupPath,
                out NavigationViewItem? groupItem) => groupItem,
            MainPage.FileHome => MyFilesHeader,
            MainPage.Canvas when currentDocumentPath is not null &&
                documentNavigationItems.TryGetValue(
                    currentDocumentPath,
                out NavigationViewItem? documentItem) => documentItem,
            MainPage.Canvas when currentCollaborationRoom is not null => CollaborationNavigationItem,
            MainPage.Canvas when groupNavigationItems.TryGetValue(
                activeGroupPath,
                out NavigationViewItem? activeGroupItem) => activeGroupItem,
            MainPage.Canvas => MyFilesHeader,
            MainPage.Collaboration => CollaborationNavigationItem,
            _ => ShellNavigationView.SelectedItem,
        };

        if (page is MainPage.Home or MainPage.FileHome)
        {
            QueueMissingFileCovers();
        }
    }
}
