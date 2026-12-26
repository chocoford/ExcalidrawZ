using System.Diagnostics;
using System.Globalization;
using ExcalidrawZ.Domain.Presentation;
using ExcalidrawZ.App.Views;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Core;

namespace ExcalidrawZ.App;

public sealed partial class PresentationWindow
{
    private readonly PresentationKeyboardInput keyboardInput = new();
    private readonly PresentationWheelInput wheelInput = new();
    private readonly Stopwatch inputClock = Stopwatch.StartNew();
    private readonly DispatcherTimer controlsTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly DispatcherTimer numberTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly MenuFlyout playbackMenu = new();
    private readonly PresentationOverview overview = new() { Visibility = Visibility.Collapsed };
    private Point? lastPointerPosition;
    private (uint Id, Point Start)? touchStart;
    private bool suppressStageTap;
    private bool pointerOverControls;
    private bool menuOpen;

    private void InitializePlaybackInteraction()
    {
        InitializeOverview();
        root.AddHandler(UIElement.PreviewKeyDownEvent, new KeyEventHandler(Playback_KeyDown), true);
        root.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(Playback_PointerMoved), true);
        root.PointerWheelChanged += Playback_PointerWheelChanged;
        stage.Tapped += Stage_Tapped;
        stage.PointerPressed += Stage_PointerPressed;
        stage.PointerReleased += Stage_PointerReleased;
        stage.PointerCanceled += (_, _) => CancelTouch();
        stage.PointerCaptureLost += (_, _) => CancelTouch();
        stage.ContextFlyout = playbackMenu;
        playbackMenu.Opening += (_, _) => { ClearNumberInput(); CancelTouch(); menuOpen = true; controlsTimer.Stop(); BuildPlaybackMenu(); };
        playbackMenu.Closed += (_, _) =>
        {
            menuOpen = false;
            if (closed) return;
            if (overview.Visibility == Visibility.Visible) overview.FocusSlides();
            else { stageSurface.Focus(FocusState.Programmatic); ShowControls(); }
        };
        controlsTimer.Tick += (_, _) =>
        {
            if (pointerOverControls || HasKeyboardControlFocus() || menuOpen || overview.Visibility == Visibility.Visible) return;
            HideControls();
        };
        numberTimer.Tick += (_, _) => ClearNumberInput();
        root.Loaded += (_, _) => { stageSurface.Focus(FocusState.Programmatic); ShowControls(); };
        Activated += (_, args) =>
        {
            if (args.WindowActivationState == WindowActivationState.Deactivated)
            {
                controlsTimer.Stop(); ClearNumberInput(); wheelInput.Clear(); CancelTouch();
            }
            else if (!closed) ShowControls();
        };
    }

    private static bool IsKeyDown(VirtualKey key) => (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) != 0;

    private void Playback_KeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (closed || menuOpen) return;
        bool control = IsKeyDown(VirtualKey.Control), alt = IsKeyDown(VirtualKey.Menu), shift = IsKeyDown(VirtualKey.Shift);
        if (overview.Visibility == Visibility.Visible)
        {
            if (args.Key == VirtualKey.Escape || (control && !alt && !shift && args.Key == VirtualKey.S))
            {
                if (!args.KeyStatus.WasKeyDown) HideOverview();
                args.Handled = true;
            }
            else if (args.Key is VirtualKey.Enter or VirtualKey.Space && !control && !alt && overview.TryActivateSelection())
            {
                args.Handled = true;
            }
            return;
        }

        // Let a focused toolbar button consume Enter/Space before global navigation.
        if (args.Key is VirtualKey.Enter or VirtualKey.Space && keyboardInput.PendingSlideNumber.Length == 0 &&
            root.XamlRoot is { } xamlRoot && FocusManager.GetFocusedElement(xamlRoot) is Button)
            return;

        int rawKey = (int)args.Key;
        string key = rawKey switch
        {
            >= 48 and <= 57 => (rawKey - 48).ToString(CultureInfo.InvariantCulture),
            >= 96 and <= 105 => (rawKey - 96).ToString(CultureInfo.InvariantCulture),
            190 => ".",
            188 => ",",
            _ => args.Key.ToString(),
        };
        PresentationInputAction? action = keyboardInput.HandleKey(key, slides.Length, control, alt, shift, args.KeyStatus.WasKeyDown);
        if (action is null) { if (keyboardInput.PendingSlideNumber.Length == 0) numberTimer.Stop(); return; }
        args.Handled = true;
        numberTimer.Stop();
        if (keyboardInput.PendingSlideNumber.Length > 0) numberTimer.Start();
        if (action.Value.Command != PresentationCommand.None) Execute(action.Value);
    }

    private void Stage_Tapped(object sender, TappedRoutedEventArgs args)
    {
        args.Handled = true;
        if (suppressStageTap) { suppressStageTap = false; return; }
        if (menuOpen || closed) return;
        stageSurface.Focus(FocusState.Programmatic);
        Execute(new(PresentationCommand.Next));
    }

    private void Stage_PointerPressed(object sender, PointerRoutedEventArgs args)
    {
        if (closed || menuOpen || overview.Visibility == Visibility.Visible) return;
        suppressStageTap = false;
        if (args.Pointer.PointerDeviceType != PointerDeviceType.Touch) return;
        touchStart = (args.Pointer.PointerId, args.GetCurrentPoint(stage).Position);
        stage.CapturePointer(args.Pointer);
    }

    private void Stage_PointerReleased(object sender, PointerRoutedEventArgs args)
    {
        if (closed || menuOpen) { CancelTouch(); return; }
        if (touchStart is not { } touch || touch.Id != args.Pointer.PointerId) return;
        Point point = args.GetCurrentPoint(stage).Position;
        double x = point.X - touch.Start.X, y = point.Y - touch.Start.Y;
        touchStart = null;
        suppressStageTap = Math.Abs(x) > 8 || Math.Abs(y) > 8;
        stage.ReleasePointerCapture(args.Pointer);
        if (Math.Abs(x) > 40 && Math.Abs(x) > Math.Abs(y))
        {
            stageSurface.Focus(FocusState.Programmatic);
            Execute(new(x < 0 ? PresentationCommand.Next : PresentationCommand.Previous));
        }
    }

    private void CancelTouch()
    {
        if (touchStart is null) return;
        touchStart = null; suppressStageTap = true;
        stage.ReleasePointerCaptures();
    }

    private void Playback_PointerMoved(object sender, PointerRoutedEventArgs args)
    {
        if (args.Pointer.PointerDeviceType != PointerDeviceType.Mouse) return;
        Point point = args.GetCurrentPoint(root).Position;
        pointerOverControls = args.OriginalSource is DependencyObject source && IsDescendant(source, controls);
        if (lastPointerPosition is not { } old || Math.Abs(point.X - old.X) > 2 || Math.Abs(point.Y - old.Y) > 2)
        {
            lastPointerPosition = point;
            ShowControls();
        }
    }

    private void Playback_PointerWheelChanged(object sender, PointerRoutedEventArgs args)
    {
        if (closed || menuOpen || overview.Visibility == Visibility.Visible) return;
        var properties = args.GetCurrentPoint(root).Properties;
        if (properties.IsHorizontalMouseWheel) return;
        args.Handled = true;
        int direction = wheelInput.Push(properties.MouseWheelDelta, inputClock.Elapsed);
        if (direction != 0) Execute(new(direction > 0 ? PresentationCommand.Next : PresentationCommand.Previous), fromWheel: true);
    }

    private static bool IsDescendant(DependencyObject value, DependencyObject ancestor)
    {
        for (DependencyObject? current = value; current is not null; current = VisualTreeHelper.GetParent(current))
            if (ReferenceEquals(current, ancestor)) return true;
        return false;
    }

    private bool HasKeyboardControlFocus() => root.XamlRoot is { } xamlRoot &&
        FocusManager.GetFocusedElement(xamlRoot) is Control { FocusState: FocusState.Keyboard } focused && IsDescendant(focused, controls);

    private void ShowControls()
    {
        if (closed || playback.BlankScreen != PresentationBlankScreen.None || overview.Visibility == Visibility.Visible) return;
        controls.Visibility = Visibility.Visible;
        controlsTimer.Stop();
        if (!menuOpen) controlsTimer.Start();
    }

    private void HideControls()
    {
        if (closed) return;
        if (playback.BlankScreen == PresentationBlankScreen.None && HasKeyboardControlFocus()) return;
        if (root.XamlRoot is { } xamlRoot && FocusManager.GetFocusedElement(xamlRoot) is DependencyObject focused && IsDescendant(focused, controls))
            stageSurface.Focus(FocusState.Programmatic);
        controlsTimer.Stop(); controls.Visibility = Visibility.Collapsed;
    }

    private void ClearNumberInput() { keyboardInput.Clear(); numberTimer.Stop(); }

    private void ShowPlaybackMenu()
    {
        if (!closed) playbackMenu.ShowAt(stage, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions
        {
            Position = lastPointerPosition ?? new Point(stage.ActualWidth / 2, stage.ActualHeight / 2),
        });
    }

    private void BuildPlaybackMenu()
    {
        playbackMenu.Items.Clear();
        playbackMenu.Items.Add(MenuItem(playback.IsAtEnd ? AppText.Get("EndPresentation_908b34f") : AppText.Get("Next_1ff57a2"), "\uE72A", PresentationCommand.Next));
        playbackMenu.Items.Add(MenuItem(AppText.Get("Previous_a57b08a"), "\uE72B", PresentationCommand.Previous,
            playback.SelectedIndex > 0 || playback.IsAtEnd || playback.BlankScreen != PresentationBlankScreen.None));
        playbackMenu.Items.Add(new MenuFlyoutSeparator());
        playbackMenu.Items.Add(MenuItem(AppText.Get("FirstSlide_0bab2f4"), "\uE892", PresentationCommand.First));
        playbackMenu.Items.Add(MenuItem(AppText.Get("LastSlide_4d15ece"), "\uE893", PresentationCommand.Last));
        playbackMenu.Items.Add(MenuItem(AppText.Get("AllSlides_7759419"), "\uE80A", PresentationCommand.ShowOverview));
        MenuFlyoutSubItem screen = new() { Text = AppText.Get("Screen_6e56137") };
        foreach (var (text, color, command) in new[]
        {
            ("Black screen", PresentationBlankScreen.Black, PresentationCommand.ToggleBlackScreen),
            ("White screen", PresentationBlankScreen.White, PresentationCommand.ToggleWhiteScreen),
        })
        {
            ToggleMenuFlyoutItem toggle = new() { Text = text, IsChecked = playback.BlankScreen == color };
            toggle.Click += (_, _) => Execute(new(command)); screen.Items.Add(toggle);
        }
        screen.Items.Add(MenuItem(AppText.Get("Resume_d640c74"), "\uE768", PresentationCommand.Resume, playback.BlankScreen != PresentationBlankScreen.None));
        playbackMenu.Items.Add(screen);
        playbackMenu.Items.Add(new MenuFlyoutSeparator());
        playbackMenu.Items.Add(MenuItem(AppText.Get("EndPresentation_908b34f"), "\uE711", PresentationCommand.Exit));
    }

    private MenuFlyoutItem MenuItem(string text, string glyph, PresentationCommand command, bool enabled = true)
    {
        MenuFlyoutItem item = new() { Text = text, Icon = new FontIcon { Glyph = glyph }, IsEnabled = enabled };
        item.Click += (_, _) => Execute(new(command)); return item;
    }

    private void InitializeOverview()
    {
        overview.SetSlides(slides.Select((slide, index) => new PresentationOverviewSlide(index, index + 1, slide.Title, slide.Image)).ToArray());
        overview.SlideChosen += (_, index) => SelectOverviewSlide(index);
        overview.CloseRequested += (_, _) => HideOverview();
        root.Children.Add(overview);
    }

    private void ShowOverview()
    {
        if (closed) return;
        ClearNumberInput(); wheelInput.Clear(); controlsTimer.Stop(); CompleteTransition();
        controls.Visibility = Visibility.Collapsed; overview.Visibility = Visibility.Visible;
        overview.SelectSlide(playback.SelectedIndex);
        DispatcherQueue.TryEnqueue(() => { if (!closed && overview.Visibility == Visibility.Visible) overview.FocusSlides(); });
    }

    private void HideOverview()
    {
        overview.Visibility = Visibility.Collapsed;
        if (!closed) { stageSurface.Focus(FocusState.Programmatic); ShowControls(); }
    }

    private void SelectOverviewSlide(int index)
    {
        HideOverview(); Execute(new(PresentationCommand.GoToSlide, index));
    }

    private void StopPlaybackInteraction()
    {
        controlsTimer.Stop(); numberTimer.Stop(); inputClock.Stop();
        if (menuOpen) playbackMenu.Hide();
    }
}
