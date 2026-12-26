using ExcalidrawZ.Domain.Presentation;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.Graphics;

namespace ExcalidrawZ.App;

public sealed record PresentationWindowSlide(string Title, PresentationPage Page, BitmapImage Image);

public sealed partial class PresentationWindow : Window
{
    private readonly Grid root = new() { Background = new SolidColorBrush(Microsoft.UI.Colors.Black) };
    private readonly Grid stage = new() { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
    private readonly UserControl stageSurface = new() { IsTabStop = true, HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly Border blankScreen = new() { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly TextBlock endMessage = new() { Text = AppText.Get("EndOfPresentation_37a358b"), FontSize = 20, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly Image outgoing = new() { Stretch = Stretch.Uniform, Margin = new Thickness(24), IsHitTestVisible = false, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new CompositeTransform() };
    private readonly Image incoming = new() { Stretch = Stretch.Uniform, Margin = new Thickness(24), IsHitTestVisible = false, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new CompositeTransform() };
    private readonly Grid controls = new() { RowDefinitions = { new() { Height = GridLength.Auto }, new() { Height = new GridLength(1, GridUnitType.Star) }, new() { Height = GridLength.Auto } }, Margin = new Thickness(24) };
    private readonly TextBlock counter = new() { Foreground = new SolidColorBrush(Microsoft.UI.Colors.White), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock slideTitle = new() { Foreground = new SolidColorBrush(Microsoft.UI.Colors.White), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button previous;
    private readonly Button next;
    private readonly PresentationWindowSlide[] slides;
    private readonly PresentationPlayback playback;
    private Storyboard? animation;
    private readonly Windows.UI.ViewManagement.UISettings playbackSettings = new();
    private bool closed;
    private bool exitRequested;

    public PresentationWindow(string title, IReadOnlyList<PresentationWindowSlide> source, string? initialId, PointInt32 origin)
    {
        slides = source.Where(slide => !slide.Page.IsHidden).ToArray();
        playback = new(slides.Select(slide => slide.Page), initialId);
        Title = title;
        Content = root;
        stageSurface.Content = stage;
        stage.Children.Add(outgoing); stage.Children.Add(incoming); stage.Children.Add(blankScreen); stage.Children.Add(endMessage);
        root.Children.Add(stageSurface); root.Children.Add(controls);
        Grid top = new() { ColumnDefinitions = { new() { Width = new GridLength(1, GridUnitType.Star) }, new() { Width = GridLength.Auto } }, ColumnSpacing = 16 };
        top.Children.Add(new TextBlock { Text = title, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        Button exit = IconButton("\uE711", "End presentation", Exit);
        Grid.SetColumn(exit, 1); top.Children.Add(exit); controls.Children.Add(top);
        Grid bottom = new() { ColumnDefinitions = { new() { Width = new GridLength(1, GridUnitType.Star) }, new() { Width = GridLength.Auto } }, ColumnSpacing = 16 };
        bottom.Children.Add(slideTitle);
        StackPanel navigation = new() { Orientation = Orientation.Horizontal, Spacing = 12 };
        previous = IconButton("\uE72B", "Previous slide", () => Execute(new(PresentationCommand.Previous)));
        next = IconButton("\uE72A", "Next slide", () => Execute(new(PresentationCommand.Next)));
        navigation.Children.Add(previous); navigation.Children.Add(counter); navigation.Children.Add(next);
        navigation.Children.Add(IconButton("\uE80A", "All slides", ShowOverview));
        navigation.Children.Add(IconButton("\uE712", "Presentation options", () => ShowPlaybackMenu()));
        Grid.SetColumn(navigation, 1); bottom.Children.Add(navigation); Grid.SetRow(bottom, 2); controls.Children.Add(bottom);
        stage.SizeChanged += (_, _) => CompleteTransition();
        InitializePlaybackInteraction();
        Closed += (_, _) => { closed = true; animation?.Stop(); animation = null; StopPlaybackInteraction(); };
        AppWindow.Move(origin);
        AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
        incoming.Source = slides[playback.SelectedIndex].Image;
        UpdateControls();
    }

    private static Button IconButton(string glyph, string label, Action action)
    {
        Button button = new() { Content = new FontIcon { Glyph = glyph, FontSize = 16 }, Width = 40, Height = 36, Padding = new Thickness(0), Foreground = new SolidColorBrush(Microsoft.UI.Colors.White), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(180, 40, 40, 40)), BorderThickness = new Thickness(0) };
        ToolTipService.SetToolTip(button, label); Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, label);
        button.Click += (_, _) => action();
        return button;
    }
    private void Exit()
    {
        if (closed || exitRequested) return;
        exitRequested = true;
        DispatcherQueue.TryEnqueue(() => { if (!closed) Close(); });
    }
    private void UpdateControls()
    {
        counter.Text = $"{playback.SelectedIndex + 1} / {slides.Length}";
        slideTitle.Text = playback.IsAtEnd ? AppText.Get("EndOfPresentation_37a358b") : slides[playback.SelectedIndex].Title;
        previous.IsEnabled = playback.SelectedIndex > 0 || playback.IsAtEnd || playback.BlankScreen != PresentationBlankScreen.None;
        ToolTipService.SetToolTip(next, playback.IsAtEnd ? AppText.Get("EndPresentation_908b34f") : AppText.Get("NextSlide_cdc93d1"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(next, playback.IsAtEnd ? AppText.Get("EndPresentation_908b34f") : AppText.Get("NextSlide_cdc93d1"));
        blankScreen.Background = new SolidColorBrush(playback.BlankScreen == PresentationBlankScreen.White ? Microsoft.UI.Colors.White : Microsoft.UI.Colors.Black);
        blankScreen.Visibility = playback.BlankScreen != PresentationBlankScreen.None || playback.IsAtEnd ? Visibility.Visible : Visibility.Collapsed;
        endMessage.Visibility = playback.IsAtEnd && playback.BlankScreen == PresentationBlankScreen.None ? Visibility.Visible : Visibility.Collapsed;
    }
    private void CompleteTransition()
    {
        animation?.Stop(); animation = null;
        outgoing.Source = null; outgoing.Opacity = 0;
        incoming.Opacity = 1;
        foreach (Image image in new[] { incoming, outgoing })
        {
            CompositeTransform transform = (CompositeTransform)image.RenderTransform;
            transform.TranslateX = 0; transform.ScaleX = 1; transform.ScaleY = 1;
        }
    }
    private void Execute(PresentationInputAction action, bool fromWheel = false)
    {
        if (closed || exitRequested) return;
        ClearNumberInput();
        if (!fromWheel) wheelInput.Clear();
        if (action.Command == PresentationCommand.ShowOverview) { ShowOverview(); return; }
        if (action.Command == PresentationCommand.ShowMenu) { ShowPlaybackMenu(); return; }
        CompleteTransition();
        var result = playback.Execute(action);
        if (result.ShouldExit) { Exit(); return; }
        UpdateControls();
        HideControls();
        if (result.Navigation is not { } navigation) return;
        outgoing.Source = slides[navigation.FromIndex].Image;
        incoming.Source = slides[navigation.ToIndex].Image;
        if (navigation.Transition == "none" || !playbackSettings.AnimationsEnabled) { outgoing.Source = null; return; }
        animation = new Storyboard();
        Animate(incoming, "Opacity", 0, 1, navigation.Duration);
        Animate(outgoing, "Opacity", 1, 0, navigation.Duration);
        double sign = navigation.IsForward ? 1 : -1;
        if (navigation.Transition == "slide")
        {
            Animate(incoming, "(UIElement.RenderTransform).(CompositeTransform.TranslateX)", sign * stage.ActualWidth, 0, navigation.Duration);
            Animate(outgoing, "(UIElement.RenderTransform).(CompositeTransform.TranslateX)", 0, -sign * stage.ActualWidth, navigation.Duration);
        }
        if (navigation.Transition == "zoom")
            foreach (string axis in new[] { "ScaleX", "ScaleY" })
            {
                Animate(incoming, $"(UIElement.RenderTransform).(CompositeTransform.{axis})", 1 - sign * 0.06, 1, navigation.Duration);
                Animate(outgoing, $"(UIElement.RenderTransform).(CompositeTransform.{axis})", 1, 1 + sign * 0.06, navigation.Duration);
            }
        Storyboard active = animation;
        active.Completed += (_, _) => { if (ReferenceEquals(animation, active)) CompleteTransition(); };
        active.Begin();
    }
    private void Animate(Image image, string property, double from, double to, double seconds)
    {
        DoubleAnimation value = new() { From = from, To = to, Duration = new Duration(TimeSpan.FromSeconds(seconds)), EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } };
        Storyboard.SetTarget(value, image); Storyboard.SetTargetProperty(value, property); animation!.Children.Add(value);
    }
}
