using ExcalidrawZ.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private bool isOpeningHomeSearchResult;

    private void HomeSearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason == AutoSuggestionBoxTextChangeReason.SuggestionChosen) return;
        UpdateHomeSearchSuggestions(sender, args.Reason == AutoSuggestionBoxTextChangeReason.UserInput);
    }

    private void HomeSearchBox_GotFocus(object sender, RoutedEventArgs args)
    {
        UpdateHomeSearchSuggestions(HomeSearchBox, openResults: true);
    }

    private void UpdateHomeSearchSuggestions(AutoSuggestBox searchBox, bool openResults)
    {
        ViewModel.SearchDocuments(searchBox.Text);
        searchBox.IsSuggestionListOpen = openResults && currentPage == MainPage.Home &&
            !isOpeningHomeSearchResult && ViewModel.HomeSearchResults.Count > 0;
    }

    private async void HomeSearchBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        if (isOpeningHomeSearchResult || currentPage != MainPage.Home) return;
        if (args.ChosenSuggestion is null && string.IsNullOrWhiteSpace(args.QueryText))
        {
            UpdateHomeSearchSuggestions(sender, openResults: true);
            return;
        }
        ViewModel.SearchDocuments(args.QueryText);
        SidebarDocumentItem? document = args.ChosenSuggestion as SidebarDocumentItem ?? ViewModel.HomeSearchResults.FirstOrDefault();
        if (document is null || !ViewModel.RecentDocuments.Contains(document)) return;

        isOpeningHomeSearchResult = true;
        sender.IsSuggestionListOpen = false;
        try
        {
            await OpenDocumentAsync(document.Path);
            sender.Text = string.Empty;
        }
        catch (Exception exception)
        {
            ViewModel.StatusText = AppText.Format("OpenFailed_e86bd5f", exception.Message);
        }
        finally
        {
            isOpeningHomeSearchResult = false;
            sender.IsSuggestionListOpen = false;
        }
    }
}
