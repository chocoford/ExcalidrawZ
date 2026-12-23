using ExcalidrawZ.App.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private bool isTipDialogOpen;
    private bool startupWhatsNewHandled;
    private double requestedTipModalWidth = 720;
    private TaskCompletionSource<bool>? tipModalCompletion;

    private async void WhatsNewTip_Click(object sender, RoutedEventArgs e) => await ShowWhatsNewAsync();

    private async Task ShowStartupWhatsNewAsync()
    {
        if (isDisposed || startupWhatsNewHandled) return;
#if !DEBUG
        if (!preferencesService.ShouldShowWhatsNew(GetWhatsNewVersion())) return;
#endif
        await Task.Delay(TimeSpan.FromSeconds(1));
        if (isDisposed || startupWhatsNewHandled) return;

        startupWhatsNewHandled = true;
        if (isClosingAfterFlush || currentPage != MainPage.Home || !AppWindow.IsVisible) return;
        await ShowWhatsNewAsync();
    }

    private async Task ShowWhatsNewAsync()
    {
        if (isDisposed || isTipDialogOpen || RootGrid.XamlRoot is null) return;
        startupWhatsNewHandled = true;
        if (!await ShowTipDialogAsync(null, new WhatsNewView(), maxWidth: 780) || isDisposed) return;
#if !DEBUG
        await preferencesService.AcknowledgeWhatsNewAsync(GetWhatsNewVersion());
#endif
    }

#if !DEBUG
    private static Version GetWhatsNewVersion()
    {
        try
        {
            if (Windows.ApplicationModel.Package.Current is { } package)
            {
                var version = package.Id.Version;
                return new Version(version.Major, version.Minor, version.Build, version.Revision);
            }
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            // Standalone builds use their assembly version.
        }
        return typeof(App).Assembly.GetName().Version ?? new Version(0, 0, 0, 0);
    }
#endif

    private async void AiTip_Click(object sender, RoutedEventArgs e)
    {
        await ShowTipDialogAsync(
            AppText.Get("AiChat"),
            new TipDetailView(
                AppText.Get("WorkWithAIOnYour_f487862"),
                AppText.Get("AIChatIsDesignedFor_5bc4f11"),
                new TipDetailSection(
                    AppText.Get("StartFromTheAITab_67f615c"),
                    AppText.Get("OpenADrawingThenSwitch_d73b292")),
                new TipDetailSection(
                    AppText.Get("GiveItUsefulContext_b4febde"),
                    AppText.Get("DescribeTheResultYouWant_bd88b8a")),
                new TipDetailSection(
                    AppText.Get("ReviewGeneratedChanges_e26a755"),
                    AppText.Get("GeneratedEditsMayUpdateThe_f8fd01f")),
                new TipDetailSection(
                    AppText.Get("PromptIdeas_168e0f7"),
                    AppText.Get("OrganizeThisFlowchartIntoClear_f34fa97"))));
    }

    private async void OrganizeFilesTip_Click(object sender, RoutedEventArgs e)
    {
        await ShowTipDialogAsync(
            AppText.Get("OrganizeFiles"),
            new TipDetailView(
                AppText.Get("HowToOrganizeYourFiles_7adbdee"),
                AppText.Get("GroupsAndSortingToolsKeep_6728726"),
                new TipDetailSection(
                    AppText.Get("ViewFilesYourWay_698e9c3"),
                    AppText.Get("SortByTimeToFind_031a828")),
                new TipDetailSection(
                    AppText.Get("CreateGroupsForClarity_d110cba"),
                    AppText.Get("UseGroupsToKeepDrafts_34f77aa"),
                    new Uri("https://pub-2983ae3d3c894bd08530707492e919db.r2.dev/ExcalidrawZ%20-%20Organize%20files.mov")),
                new TipDetailSection(
                    AppText.Get("MoveAcrossSpaces_a7622ff"),
                    AppText.Get("DrawingsCanMoveBetweenThe_3434dc1"))));
    }

    private async void FileHistoryTip_Click(object sender, RoutedEventArgs e)
    {
        await ShowTipDialogAsync(
            AppText.Get("FileHistory"),
            new TipDetailView(
                AppText.Get("RestoreEarlierDrawingVersions_3f6734b"),
                AppText.Get("FileHistoryKeepsSnapshotsTied_1369ad1"),
                new TipDetailSection(
                    AppText.Get("OpenFileHistory_09ac70c"),
                    AppText.Get("OpenADrawingAndChoose_82967c6"),
                    new Uri("https://pub-2983ae3d3c894bd08530707492e919db.r2.dev/ExcalidrawZ%20File%20History%20guide.mov")),
                new TipDetailSection(
                    AppText.Get("KeepSnapshotsInMind_60ca60e"),
                    AppText.Get("HistoryBelongsToItsDrawing_3ec4a6f"))));
    }

    private async void ShareTip_Click(object sender, RoutedEventArgs e)
    {
        await ShowTipDialogAsync(
            AppText.Get("Share"),
            new TipDetailView(
                AppText.Get("SharingYourWorkInExcalidrawZ_61e3da0"),
                AppText.Get("ExportYourDrawingsInThe_1c20194"),
                new TipDetailSection(
                    AppText.Get("ExportAnImage_296d66a"),
                    AppText.Get("UseTheShareControlTo_5e5acea"),
                    new Uri("https://pub-2983ae3d3c894bd08530707492e919db.r2.dev/ExcalidrawZ%20-%20Share%20image.mov")),
                new TipDetailSection(
                    AppText.Get("ExportADrawingFile_c8929fa"),
                    AppText.Get("ExportAnExcalidrawCompatibleFile_06de2c7"),
                    new Uri("https://pub-2983ae3d3c894bd08530707492e919db.r2.dev/ExcalidrawZ%20-%20Share%20file.mov")),
                new TipDetailSection(
                    AppText.Get("ExportAPDF_7fc443b"),
                    AppText.Get("VectorPDFExportPreservesSharp_04c19e4"),
                    new Uri("https://pub-2983ae3d3c894bd08530707492e919db.r2.dev/ExcalidrawZ%20-%20Share%20PDF.mov")),
                new TipDetailSection(
                    AppText.Get("ArchiveYourLibrary_6c3daec"),
                    AppText.Get("ArchiveCollectsTheDrawingsStored_74a7fd6"))));
    }

    private async Task<bool> ShowTipDialogAsync(
        string? title,
        FrameworkElement content,
        double maxWidth = 720)
    {
        if (isDisposed || isTipDialogOpen || RootGrid.XamlRoot is null)
        {
            return false;
        }

        isTipDialogOpen = true;
        tipModalCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            requestedTipModalWidth = maxWidth;
            TipModalTitleText.Text = title ?? string.Empty;
            TipModalTitleText.Visibility = title is null
                ? Visibility.Collapsed
                : Visibility.Visible;
            TipModalContent.Content = content;
            UpdateTipModalChromeTheme();
            UpdateTipModalSize();
            TipModalOverlay.Visibility = Visibility.Visible;
            TipModalCloseButton.Focus(FocusState.Programmatic);

            return await tipModalCompletion.Task;
        }
        finally
        {
            if (!isDisposed)
            {
                TipModalOverlay.Visibility = Visibility.Collapsed;
                TipModalContent.Content = null;
                TipModalTitleText.Text = string.Empty;
            }
            tipModalCompletion = null;
            isTipDialogOpen = false;
        }
    }

    private void TipModalCloseButton_Click(object sender, RoutedEventArgs e)
    {
        tipModalCompletion?.TrySetResult(true);
    }

    private void TipModalOverlay_KeyDown(
        object sender,
        Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Escape)
        {
            return;
        }

        e.Handled = true;
        tipModalCompletion?.TrySetResult(true);
    }

    private void TipModalOverlay_SizeChanged(
        object sender,
        SizeChangedEventArgs e)
    {
        if (TipModalOverlay.Visibility == Visibility.Visible)
        {
            UpdateTipModalSize();
        }
    }

    private void UpdateTipModalSize()
    {
        double availableWidth = Math.Max(320, RootGrid.ActualWidth - 48);
        double availableHeight = Math.Max(360, RootGrid.ActualHeight - 48);
        TipModalCard.Width = Math.Min(requestedTipModalWidth, availableWidth);
        TipModalCard.MaxHeight = availableHeight;
        TipModalContent.MaxHeight = Math.Max(240, availableHeight - 124);
    }

    private void UpdateTipModalChromeTheme()
    {
        var backgroundColor = TipModalCard.Background is SolidColorBrush backgroundBrush
            ? backgroundBrush.Color
            : Microsoft.UI.ColorHelper.FromArgb(255, 243, 243, 243);
        var transparentBackgroundColor = Microsoft.UI.ColorHelper.FromArgb(
            0,
            backgroundColor.R,
            backgroundColor.G,
            backgroundColor.B);

        TipModalTopSolidStop.Color = backgroundColor;
        TipModalTopTransparentStop.Color = transparentBackgroundColor;
        TipModalBottomTransparentStop.Color = transparentBackgroundColor;
        TipModalBottomSolidStop.Color = backgroundColor;
    }
}
