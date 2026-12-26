using ExcalidrawZ.Storage.Cloud;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace ExcalidrawZ.App.Views;

internal sealed class CloudConflictResolutionView : Grid
{
    private readonly Grid versions = new() { ColumnDefinitions = { new() { Width = new GridLength(1, GridUnitType.Star) }, new() { Width = new GridLength(1, GridUnitType.Star) } }, ColumnSpacing = 16 };
    private readonly ProgressRing loading = new() { Width = 28, Height = 28, IsActive = true };
    private readonly InfoBar error = new() { Severity = InfoBarSeverity.Error, IsClosable = false };
    private readonly Button resolve = new() { Content = AppText.Get("KeepSelectedVersion_ea099fd"), IsEnabled = false };
    private readonly Button close = new(), cancel = new() { Content = AppText.Get("Cancel") }, refresh = new() { Content = AppText.Get("RefreshVersions_1f56927"), Visibility = Visibility.Collapsed };
    private readonly TextBlock consequence = new() { TextWrapping = TextWrapping.Wrap, MaxWidth = 420 };
    private CloudConflictSnapshot? snapshot;
    private bool busy;
    internal event Action? CloseRequested, RefreshRequested;
    internal event Action<CloudConflictChoice>? ResolveRequested;
    internal CloudConflictResolutionView(string name)
    {
        RowDefinitions.Add(new() { Height = GridLength.Auto }); RowDefinitions.Add(new() { Height = GridLength.Auto }); RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) }); RowDefinitions.Add(new() { Height = GridLength.Auto }); RowDefinitions.Add(new() { Height = GridLength.Auto }); RowSpacing = 18;
        Grid heading = new() { ColumnDefinitions = { new() { Width = new GridLength(1, GridUnitType.Star) }, new() { Width = GridLength.Auto } }, ColumnSpacing = 12 };
        StackPanel title = new() { Spacing = 5 }; title.Children.Add(new TextBlock { Text = AppText.Get("ChooseAVersionToKeep_cde9e83"), FontSize = 22, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold }); title.Children.Add(new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis }); heading.Children.Add(title);
        close.Content = new FontIcon { Glyph = "\uE711", FontSize = 14 }; close.Style = (Style)Application.Current.Resources["SubtleButtonStyle"]; close.Click += (_, _) => CloseRequested?.Invoke(); SetColumn(close, 1); heading.Children.Add(close); Children.Add(heading);
        TextBlock description = new() { Text = AppText.Get("ThisDrawingChangedBothHere_61651cb"), TextWrapping = TextWrapping.Wrap }; SetRow(description, 1); Children.Add(description);
        Grid body = new() { MinHeight = 180 }; body.Children.Add(new ScrollViewer { Content = versions, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }); body.Children.Add(loading); SetRow(body, 2); Children.Add(body);
        StackPanel notices = new() { Spacing = 8 }; notices.Children.Add(error); notices.Children.Add(refresh); notices.Children.Add(consequence); SetRow(notices, 3); Children.Add(notices);
        Grid commands = new() { ColumnDefinitions = { new() { Width = new GridLength(1, GridUnitType.Star) }, new() { Width = GridLength.Auto } } };
        cancel.HorizontalAlignment = HorizontalAlignment.Left; cancel.Click += (_, _) => CloseRequested?.Invoke(); commands.Children.Add(cancel);
        resolve.Style = (Style)Application.Current.Resources["AccentButtonStyle"]; resolve.Click += (_, _) => { if (resolve.Tag is CloudConflictChoice choice) ResolveRequested?.Invoke(choice); }; SetColumn(resolve, 1); commands.Children.Add(resolve); SetRow(commands, 4); Children.Add(commands);
        commands.RowDefinitions.Add(new() { Height = GridLength.Auto }); commands.RowDefinitions.Add(new() { Height = GridLength.Auto }); commands.RowSpacing = 8;
        versions.RowDefinitions.Add(new() { Height = GridLength.Auto }); versions.RowDefinitions.Add(new() { Height = GridLength.Auto }); versions.RowSpacing = 12;
        void Adapt()
        {
            bool compact = ActualWidth < 600;
            versions.ColumnDefinitions[1].Width = compact ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
            for (int index = 0; index < versions.Children.Count; index++) { SetColumn((FrameworkElement)versions.Children[index], compact ? 0 : index); SetRow((FrameworkElement)versions.Children[index], compact ? index : 0); }
            bool stacked = ActualWidth < 420;
            commands.ColumnDefinitions[1].Width = stacked ? new GridLength(0) : GridLength.Auto;
            SetColumn(resolve, stacked ? 0 : 1); SetRow(cancel, stacked ? 1 : 0);
        }
        SizeChanged += (_, _) => Adapt();
        refresh.Click += (_, _) => RefreshRequested?.Invoke();
    }
    internal void SetLoading() { snapshot = null; resolve.Tag = null; versions.Children.Clear(); loading.IsActive = true; loading.Visibility = Visibility.Visible; resolve.IsEnabled = false; error.IsOpen = false; refresh.Visibility = Visibility.Collapsed; consequence.Text = ""; }
    internal void SetSnapshot(CloudConflictSnapshot value, ImageSource? local, ImageSource? remote)
    {
        snapshot = value; loading.IsActive = false; loading.Visibility = Visibility.Collapsed;
        AddVersion("Local version", CloudConflictChoice.Local, local, value.Local is null, 0);
        AddVersion("Cloud version", CloudConflictChoice.Remote, remote, value.Remote is null, 1);
    }
    private void AddVersion(string title, CloudConflictChoice choice, ImageSource? preview, bool deleted, int column)
    {
        StackPanel content = new() { Spacing = 12, Padding = new Thickness(12) };
        content.Children.Add(new TextBlock { Text = title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        Grid image = new() { Height = 200, Background = (Brush)Application.Current.Resources["ControlAltFillColorSecondaryBrush"] };
        if (preview is not null) image.Children.Add(new Image { Source = preview, Stretch = Stretch.Uniform, Margin = new Thickness(8) });
        else image.Children.Add(new TextBlock { Text = deleted ? AppText.Get("ThisVersionWasDeleted_4703217") : AppText.Get("ThisVersionIsLockedIts_97fc494"), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(16), VerticalAlignment = VerticalAlignment.Center });
        content.Children.Add(image);
        RadioButton card = new() { Content = content, GroupName = "CloudConflictVersion", HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch, HorizontalAlignment = HorizontalAlignment.Stretch };
        card.Checked += (_, _) =>
        {
            resolve.Tag = choice; resolve.Content = deleted ? AppText.Get("KeepDeletion_21f0e91") : choice == CloudConflictChoice.Local ? AppText.Get("KeepLocalVersion_7c32e81") : AppText.Get("KeepCloudVersion_49eeb19"); resolve.IsEnabled = !busy;
            resolve.Style = (Style)Application.Current.Resources[deleted ? "DangerButtonStyle" : "AccentButtonStyle"];
            consequence.Text = deleted ? AppText.Get("TheOtherVersionWillBe_fdd0cda") : choice == CloudConflictChoice.Local ? AppText.Get("TheCloudDrawingWillBe_d9c749b") : AppText.Get("TheLocalDrawingWillBe_deb6ace");
        };
        SetColumn(card, ActualWidth < 600 ? 0 : column); SetRow(card, ActualWidth < 600 ? column : 0); versions.Children.Add(card);
    }
    internal void SetBusy(bool value) { busy = value; versions.IsHitTestVisible = !value; close.IsEnabled = cancel.IsEnabled = refresh.IsEnabled = !value; resolve.IsEnabled = !value && snapshot is not null && resolve.Tag is CloudConflictChoice; }
    internal void ShowError(string message) { snapshot = null; loading.IsActive = false; loading.Visibility = Visibility.Collapsed; error.Message = message; error.IsOpen = true; refresh.Visibility = Visibility.Visible; resolve.IsEnabled = false; }
}
