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
            if (currentPage != MainPage.Settings)
            {
                settingsReturnPage = currentPage;
            }
            ViewModel.StatusText = "Settings";
            ShowPage(MainPage.Settings);
            return;
        }

        FrameworkElement? invokedContainer = args.InvokedItemContainer as FrameworkElement;
        SidebarDocumentItem? document = args.InvokedItem as SidebarDocumentItem ??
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

        SidebarLinkedFolderItem? linkedFolder = args.InvokedItem as SidebarLinkedFolderItem ??
            invokedContainer?.DataContext as SidebarLinkedFolderItem;
        if (linkedFolder is not null)
        {
            ViewModel.StatusText = $"Linked folder: {linkedFolder.DisplayName}";
            return;
        }

        string? tag = (args.InvokedItemContainer as NavigationViewItem)?.Tag?.ToString();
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

    private void NewGroupButton_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.StatusText = "Group creation will be connected next.";
        ShowPage(MainPage.FileHome);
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
    }

    private void CreateRoomButton_Click(object sender, RoutedEventArgs e)
    {
        ShowCollaborationPreviewStatus("Room creation");
    }

    private void JoinRoomButton_Click(object sender, RoutedEventArgs e)
    {
        ShowCollaborationPreviewStatus("Joining rooms");
    }

    private void ShowCollaborationPreviewStatus(string action)
    {
        CollaborationStatusBar.Title = $"{action} is not connected yet";
        CollaborationStatusBar.Message =
            "The Windows collaboration Home is ready; encrypted room transport is the next implementation step.";
        CollaborationStatusBar.IsOpen = true;
    }

    private void SortButton_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.StatusText = "Files are sorted by most recently opened.";
    }

    private void TitleBarBackButton_Click(object sender, RoutedEventArgs e)
    {
        if (currentPage != MainPage.Settings)
        {
            return;
        }

        ShowPage(settingsReturnPage);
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
        CanvasPage.Visibility = page == MainPage.Canvas ? Visibility.Visible : Visibility.Collapsed;
        CanvasToolbar.Visibility = page == MainPage.Canvas ? Visibility.Visible : Visibility.Collapsed;
        AppIdentityPanel.Visibility = page == MainPage.Settings
            ? Visibility.Collapsed
            : Visibility.Visible;
        TitleBarBackButton.Visibility = page == MainPage.Settings
            ? Visibility.Visible
            : Visibility.Collapsed;
        CollaborationEntranceStoryboard.Stop();
        if (page == MainPage.Collaboration)
        {
            CollaborationEntranceStoryboard.Begin();
        }

        ShellNavigationView.SelectedItem = page switch
        {
            MainPage.Home => HomeNavigationItem,
            MainPage.FileHome => DefaultFilesNavigationItem,
            MainPage.Canvas when currentDocumentPath is not null &&
                documentNavigationItems.TryGetValue(
                    currentDocumentPath,
                    out NavigationViewItem? documentItem) => documentItem,
            MainPage.Canvas => DefaultFilesNavigationItem,
            MainPage.Collaboration => CollaborationNavigationItem,
            _ => ShellNavigationView.SelectedItem,
        };
    }
}
