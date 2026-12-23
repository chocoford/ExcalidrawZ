using ExcalidrawZ.Domain.Documents;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace ExcalidrawZ.App.Views;

public sealed class FileHistoryDetailView : Grid
{
    private readonly FileHistoryScenePreview preview;
    private readonly InfoBar error = new() { Severity = InfoBarSeverity.Error, IsClosable = false, Margin = new(16, 0, 16, 16) };
    private readonly Button restore = new() { Content = AppText.Get("Restore_a76e13b"), IsEnabled = false };
    private readonly Button delete = new() { Content = new FontIcon { Glyph = "\uE74D", FontSize = 16 }, Width = 36, Height = 36, Padding = new(0) };
    private bool contentReady;
    private bool isBusy;
    public event EventHandler? RestoreRequested;
    public event EventHandler? DeleteRequested;

    public FileHistoryDetailView(FileHistoryItem item, double width, ElementTheme theme)
    {
        Width = width;
        RowDefinitions.Add(new() { Height = GridLength.Auto });
        RowDefinitions.Add(new() { Height = GridLength.Auto });
        RowDefinitions.Add(new() { Height = GridLength.Auto });
        preview = new FileHistoryScenePreview(width, width * .75, theme);
        Children.Add(new Border { Child = preview, CornerRadius = new(8) });

        Grid footer = new() { Padding = new(16), ColumnSpacing = 12 };
        footer.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        StackPanel text = new() { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = item.Title, FontSize = 18, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(new TextBlock { Text = item.Date, FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"] });
        footer.Children.Add(text);
        StackPanel actions = new() { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        ToolTipService.SetToolTip(delete, AppText.Get("DeleteCheckpoint_39ccf27"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(delete, AppText.Get("DeleteCheckpoint_39ccf27"));
        delete.Click += (_, _) => DeleteRequested?.Invoke(this, EventArgs.Empty);
        restore.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        restore.Click += (_, _) => RestoreRequested?.Invoke(this, EventArgs.Empty);
        actions.Children.Add(delete);
        actions.Children.Add(restore);
        SetColumn(actions, 1);
        footer.Children.Add(actions);
        SetRow(footer, 1);
        Children.Add(footer);
        SetRow(error, 2);
        Children.Add(error);
    }

    public void ContentReady() { contentReady = true; restore.IsEnabled = !isBusy; }
    public Task ShowPreviewAsync(ExcalidrawDocument document, CancellationToken token) => preview.ShowDocumentAsync(document, token);
    public void SetBusy(bool busy) { isBusy = busy; delete.IsEnabled = !busy; restore.IsEnabled = !busy && contentReady; }
    public void ShowError(string message) { error.Message = message; error.IsOpen = true; }
}
