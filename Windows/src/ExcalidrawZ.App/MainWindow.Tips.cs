using ExcalidrawZ.App.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private bool isTipDialogOpen;
    private double requestedTipModalWidth = 720;
    private TaskCompletionSource? tipModalCompletion;

    private async void WhatsNewTip_Click(object sender, RoutedEventArgs e)
    {
        await ShowTipDialogAsync(
            null,
            new WhatsNewView(),
            maxWidth: 780);
    }

    private async void AiTip_Click(object sender, RoutedEventArgs e)
    {
        await ShowTipDialogAsync(
            "AI chat",
            new TipDetailView(
                "Work with AI on your canvas",
                "AI Chat is designed for the drawing you are already viewing, so the conversation and generated changes stay tied to that file.",
                new TipDetailSection(
                    "Start from the AI tab",
                    "Open a drawing, then switch to the AI tab from the trailing controls. Ask AI to summarize the canvas, clean up a diagram, generate new elements, or explain what is already on the board."),
                new TipDetailSection(
                    "Give it useful context",
                    "Describe the result you want in natural language. When a prompt depends on external material, attach images or screenshots so AI can use them together with the current canvas."),
                new TipDetailSection(
                    "Review generated changes",
                    "Generated edits may update the current file or appear as proposals. Review proposals before applying them, and revert AI-made changes when a result is not what you wanted."),
                new TipDetailSection(
                    "Prompt ideas",
                    "• Organize this flowchart into clear sections.\n• Turn this rough sketch into a tidy architecture diagram.\n• Explain this canvas and list the open questions.\n• Add labels and clarify the relationships.")));
    }

    private async void OrganizeFilesTip_Click(object sender, RoutedEventArgs e)
    {
        await ShowTipDialogAsync(
            "Organize files",
            new TipDetailView(
                "How to organize your files in ExcalidrawZ",
                "Groups and sorting tools keep related drawings easy to find.",
                new TipDetailSection(
                    "View files your way",
                    "Sort by time to find recent work, sort by name for an alphabetical library, or use your own custom order."),
                new TipDetailSection(
                    "Create groups for clarity",
                    "Use groups to keep drafts, finished projects, and reference material separate. Create a group from the My files menu, then move drawings with their context menu.",
                    new Uri("https://pub-2983ae3d3c894bd08530707492e919db.r2.dev/ExcalidrawZ%20-%20Organize%20files.mov")),
                new TipDetailSection(
                    "Move across spaces",
                    "Drawings can move between the local library and linked storage. Use a row’s context menu to choose the destination.")));
    }

    private async void FileHistoryTip_Click(object sender, RoutedEventArgs e)
    {
        await ShowTipDialogAsync(
            "File history",
            new TipDetailView(
                "Restore earlier drawing versions",
                "File history keeps snapshots tied to the drawing you are working on.",
                new TipDetailSection(
                    "Open file history",
                    "Open a drawing and choose File history from the trailing canvas controls. Select a snapshot to inspect it, then restore it when you need to recover an earlier state.",
                    new Uri("https://pub-2983ae3d3c894bd08530707492e919db.r2.dev/ExcalidrawZ%20File%20History%20guide.mov")),
                new TipDetailSection(
                    "Keep snapshots in mind",
                    "History belongs to its drawing, so removing the drawing also removes its history. A file can currently retain up to 50 snapshots.")));
    }

    private async void ShareTip_Click(object sender, RoutedEventArgs e)
    {
        await ShowTipDialogAsync(
            "Share",
            new TipDetailView(
                "Sharing your work in ExcalidrawZ",
                "Export your drawings in the format that best fits where they are going next.",
                new TipDetailSection(
                    "Export an image",
                    "Use the Share control to export a PNG, choose light or dark appearance, keep a transparent background, or embed the source so the image can be edited again later.",
                    new Uri("https://pub-2983ae3d3c894bd08530707492e919db.r2.dev/ExcalidrawZ%20-%20Share%20image.mov")),
                new TipDetailSection(
                    "Export a drawing file",
                    "Export an Excalidraw-compatible file when another person needs to continue editing the drawing.",
                    new Uri("https://pub-2983ae3d3c894bd08530707492e919db.r2.dev/ExcalidrawZ%20-%20Share%20file.mov")),
                new TipDetailSection(
                    "Export a PDF",
                    "Vector PDF export preserves sharp lines at any zoom level and can be saved from the system print dialog.",
                    new Uri("https://pub-2983ae3d3c894bd08530707492e919db.r2.dev/ExcalidrawZ%20-%20Share%20PDF.mov")),
                new TipDetailSection(
                    "Archive your library",
                    "Archive collects the drawings stored in the local library and exports them together to a folder.")));
    }

    private async Task ShowTipDialogAsync(
        string? title,
        FrameworkElement content,
        double maxWidth = 720)
    {
        if (isTipDialogOpen || RootGrid.XamlRoot is null)
        {
            return;
        }

        isTipDialogOpen = true;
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

            tipModalCompletion = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
            await tipModalCompletion.Task;
        }
        finally
        {
            TipModalOverlay.Visibility = Visibility.Collapsed;
            TipModalContent.Content = null;
            TipModalTitleText.Text = string.Empty;
            tipModalCompletion = null;
            isTipDialogOpen = false;
        }
    }

    private void TipModalCloseButton_Click(object sender, RoutedEventArgs e)
    {
        tipModalCompletion?.TrySetResult();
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
        tipModalCompletion?.TrySetResult();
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
