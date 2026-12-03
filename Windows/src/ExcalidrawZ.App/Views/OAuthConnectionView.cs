using ExcalidrawZ.Storage.Cloud;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace ExcalidrawZ.App.Views;

public sealed class OAuthConnectionView : UserControl
{
    private readonly TextBlock message = new() { Text = "Complete sign-in in your browser. ExcalidrawZ will return here when authorization is finished.", TextWrapping = TextWrapping.Wrap };
    private readonly ProgressRing progress = new() { Width = 28, Height = 28, IsActive = true };
    private readonly InfoBar error = new() { IsClosable = false, IsOpen = false, Severity = InfoBarSeverity.Error };
    private readonly Button retry = new() { Content = "Try again", Visibility = Visibility.Collapsed };
    private readonly TextBlock diagnosticText = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, IsTextSelectionEnabled = true };
    private readonly Expander details = new() { Header = "Details", Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
    public event Action? CancelRequested;
    public event Action? RetryRequested;

    public OAuthConnectionView(string provider)
    {
        Grid root = new() { RowSpacing = 16, RowDefinitions = { new() { Height = GridLength.Auto }, new() { Height = new GridLength(1, GridUnitType.Star) }, new() { Height = GridLength.Auto } } };
        StackPanel body = new() { Spacing = 16 };
        Grid heading = new() { ColumnSpacing = 12, ColumnDefinitions = { new() { Width = new GridLength(1, GridUnitType.Star) }, new() { Width = GridLength.Auto } } };
        heading.Children.Add(new TextBlock { Text = "Connect " + provider, FontSize = 20, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
        Button close = new() { Content = new FontIcon { Glyph = "\uE711", FontSize = 12 }, Style = (Style)Application.Current.Resources["SubtleButtonStyle"] };
        close.Click += (_, _) => CancelRequested?.Invoke(); Grid.SetColumn(close, 1); heading.Children.Add(close); root.Children.Add(heading);
        body.Children.Add(progress); body.Children.Add(message); body.Children.Add(error);
        StackPanel diagnosticContent = new() { Spacing = 12 };
        diagnosticContent.Children.Add(new ScrollViewer { Content = diagnosticText, MaxHeight = 180, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        Button copy = new() { Content = "Copy details", HorizontalAlignment = HorizontalAlignment.Left };
        copy.Click += (_, _) =>
        {
            try { DataPackage data = new(); data.SetText(diagnosticText.Text); Clipboard.SetContent(data); }
            catch (System.Runtime.InteropServices.COMException) { message.Text = "Select the details and press Ctrl+C to copy them."; }
        };
        diagnosticContent.Children.Add(copy); details.Content = diagnosticContent; body.Children.Add(details);
        ScrollViewer scroll = new() { Content = body, HorizontalContentAlignment = HorizontalAlignment.Stretch, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetRow(scroll, 1); root.Children.Add(scroll);
        StackPanel actions = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        Button cancel = new() { Content = "Cancel" }; cancel.Click += (_, _) => CancelRequested?.Invoke();
        retry.Style = (Style)Application.Current.Resources["AccentButtonStyle"]; retry.Click += (_, _) => RetryRequested?.Invoke();
        actions.Children.Add(cancel); actions.Children.Add(retry); Grid.SetRow(actions, 2); root.Children.Add(actions); Content = root;
    }
    public void Waiting()
    { message.Text = "Complete sign-in in your browser. ExcalidrawZ will return here when authorization is finished."; progress.Visibility = Visibility.Visible; progress.IsActive = true; error.IsOpen = false; retry.Visibility = Visibility.Collapsed; details.IsExpanded = false; details.Visibility = Visibility.Collapsed; diagnosticText.Text = ""; }
    public void Completing()
    { message.Text = "Finishing your connection…"; error.IsOpen = false; }
    public void ShowError(Exception exception)
    {
        progress.IsActive = false; progress.Visibility = Visibility.Collapsed; message.Text = "The account has not been connected.";
        error.Message = exception.Message; error.Severity = InfoBarSeverity.Error; error.IsOpen = true; retry.Visibility = Visibility.Visible;
        diagnosticText.Text = exception is OAuthProviderException failure ? failure.Diagnostics : "";
        details.IsExpanded = false; details.Visibility = diagnosticText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
    public void ShowExpiredLink()
    { error.Message = "That link belongs to an earlier sign-in attempt. Complete the current browser request or try again."; error.Severity = InfoBarSeverity.Informational; error.IsOpen = true; }
}
