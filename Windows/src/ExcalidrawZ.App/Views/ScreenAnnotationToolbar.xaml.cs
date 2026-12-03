using ExcalidrawZ.Domain.Preferences;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace ExcalidrawZ.App.Views;

public sealed partial class ScreenAnnotationToolbar : UserControl
{
    private readonly Dictionary<string, ToggleButton> toolButtons = new(StringComparer.Ordinal);
    private readonly ScreenAnnotationPreferences preferences;
    private readonly MenuFlyout options = new();
    private ScreenAnnotationToolbarPlacement? placement;
    private Point? dragStart;
    private Thickness dragOrigin;
    private bool busy;
    private bool hasCaptureArea;

    public event EventHandler<string>? ToolRequested;
    public event EventHandler? LockRequested;
    public event EventHandler? ClearRequested;
    public event EventHandler? FreezeRequested;
    public event EventHandler? SaveRequested;
    public event EventHandler? ChooseFileRequested;
    public event EventHandler<bool>? CaptureAreaRequested;
    public event EventHandler? CloseRequested;
    public event EventHandler<ScreenAnnotationPreferences>? PreferencesChanged;
    public event EventHandler<ScreenAnnotationToolbarPlacement>? PlacementChanged;
    public event EventHandler? RestoreCanvasFocus;

    public ScreenAnnotationToolbar(IReadOnlyList<string> tools, ScreenAnnotationPreferences preferences, ScreenAnnotationToolbarPlacement? placement)
    {
        InitializeComponent();
        this.preferences = preferences.Copy(); this.preferences.Normalize(); this.placement = placement;
        HorizontalAlignment = HorizontalAlignment.Left; VerticalAlignment = VerticalAlignment.Top;
        foreach (string tool in tools)
        {
            int index = Tools.Children.Count;
            string? shortcut = index < 10 && tool != "lasso" ? "1234567890"[index].ToString() : null;
            Grid icon = new() { Width = 28, Height = 26 };
            icon.Children.Add(new BitmapIcon { UriSource = new Uri($"ms-appx:///Assets/Toolbar/{tool}.png"), Width = 20, Height = 20 });
            if (shortcut is not null) icon.Children.Add(new TextBlock { Text = shortcut, FontSize = 9, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom });
            ToggleButton button = new() { Content = icon, Width = 34, Height = 32, MinWidth = 34, Padding = new Thickness(0), CornerRadius = new CornerRadius(6) };
            string label = shortcut is null ? tool : $"{tool} ({shortcut})";
            ToolTipService.SetToolTip(button, label); AutomationProperties.SetName(button, label);
            button.Click += (_, _) => { SelectTool(tool); ToolRequested?.Invoke(this, tool); };
            toolButtons.Add(tool, button); Tools.Children.Add(button);
        }
        OptionsButton.Flyout = options;
        options.Opening += (_, _) => BuildOptions();
        options.Closed += (_, _) => RestoreCanvasFocus?.Invoke(this, EventArgs.Empty);
        SizeChanged += (_, _) => Reposition();
        RefreshDescription();
    }

    public ScreenAnnotationPreferences Preferences => preferences.Copy();

    public void SelectFile(string path)
    {
        preferences.SelectFile(path); RefreshDescription();
        PreferencesChanged?.Invoke(this, preferences.Copy());
    }

    public void SetCaptureArea(bool selected) => hasCaptureArea = selected;

    public void SelectTool(string? tool)
    {
        foreach (var (key, button) in toolButtons) button.IsChecked = key == tool;
    }

    public void SetLocked(bool locked) { LockButton.IsChecked = locked; LockIcon.Glyph = locked ? "\uE72E" : "\uE785"; }

    public void SetFrozen(bool frozen)
    {
        FreezeButton.IsChecked = frozen;
        FreezeIcon.Visibility = frozen ? Visibility.Collapsed : Visibility.Visible;
        LiveIcon.Visibility = frozen ? Visibility.Visible : Visibility.Collapsed;
        string label = frozen ? "Resume live screen" : "Freeze screen";
        ToolTipService.SetToolTip(FreezeButton, label);
        AutomationProperties.SetName(FreezeButton, label);
    }

    internal bool CloseOpenFlyout()
    {
        foreach (FlyoutBase flyout in new[] { OptionsButton.Flyout })
            if (flyout.IsOpen) { flyout.Hide(); return true; }
        return false;
    }

    internal void SetUnavailable(string message)
    {
        SetBusy(true);
        Progress.IsActive = false; Progress.Visibility = Visibility.Collapsed; StatusIcon.Visibility = Visibility.Visible;
        ShowStatus(message, error: true);
    }

    public void SetBusy(bool value, string? message = null)
    {
        busy = value;
        if (value) ErrorNotice.IsOpen = false;
        Tools.IsHitTestVisible = !value;
        foreach (Control control in new Control[] { LockButton, ClearButton, FreezeButton, OptionsButton, SaveButton }) control.IsEnabled = !value;
        foreach (ToggleButton button in toolButtons.Values) button.IsEnabled = !value;
        Progress.IsActive = value; Progress.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        StatusIcon.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
        if (message is null) RefreshDescription(); else ShowStatus(message);
    }

    public void ShowStatus(string message, bool error = false)
    {
        if (error)
        {
            message = string.IsNullOrWhiteSpace(message) ? "The operation failed. Please try again." : message;
            ErrorNotice.Message = message;
            ErrorNotice.IsOpen = true;
        }
        StatusText.Text = message;
        StatusText.Style = (Style)Resources[error ? "AnnotationErrorStatusStyle" : "AnnotationStatusStyle"];
        ToolTipService.SetToolTip(DragHandle, message + " · Drag to move toolbar");
    }

    public void UpdateViewport()
    {
        if (Parent is not FrameworkElement parent) return;
        MaxWidth = Math.Max(260, parent.ActualWidth - 24);
        // Only constrain the tool scroller on small screens; the top row defines the card's natural width.
        double chrome = ToolbarCard.Padding.Left + ToolbarCard.Padding.Right +
            ToolbarCard.BorderThickness.Left + ToolbarCard.BorderThickness.Right +
            LockButton.Width + CloseButton.Width +
            ToolRow.ColumnSpacing * (ToolRow.ColumnDefinitions.Count - 1);
        ToolsBorder.MaxWidth = Math.Max(0, MaxWidth - chrome);
        Reposition();
    }

    private void ToolRow_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        // ActualWidth binding can retain the initial zero/old width. Layout events also cover
        // the annotation surface's initial collapsed-to-visible reveal and viewport changes.
        if (args.NewSize.Width > 0 && ActionsRow.Width != args.NewSize.Width)
            ActionsRow.Width = ErrorNotice.Width = args.NewSize.Width;
    }

    private void BuildOptions()
    {
        options.Items.Clear();
        AddSection("Capture range", [("full", "Full screen"), ("area", "Area…")], hasCaptureArea ? "area" : "full",
            value => CaptureAreaRequested?.Invoke(this, value == "area"), persist: false);
        AddSection("Save to", [("my-files", "New Excalidraw file"), ("clipboard", "Clipboard"), ("location", "Custom location…")], preferences.Destination,
            value => preferences.SelectDestination(value));
        foreach (string path in preferences.RecentFiles.Where(File.Exists))
        {
            ToggleMenuFlyoutItem recent = new() { Text = Path.GetFileNameWithoutExtension(path),
                IsChecked = preferences.Destination == "file" && string.Equals(path, preferences.FilePath, StringComparison.OrdinalIgnoreCase) };
            ToolTipService.SetToolTip(recent, path);
            recent.Click += (_, _) => SelectFile(path); options.Items.Add(recent);
        }
        MenuFlyoutItem choose = new() { Text = "Choose drawing…", Icon = new FontIcon { Glyph = "\uE8B7" } };
        choose.Click += (_, _) => ChooseFileRequested?.Invoke(this, EventArgs.Empty); options.Items.Add(choose);
        AddSection("Format", [("raw", "Raw · editable drawing"), ("png", "PNG"), ("jpeg", "JPEG")], preferences.Format, value => preferences.Format = value);
        AddSection("Image quality", [("original", "Original"), ("balanced", "Balanced"), ("compact", "Compact")], preferences.Quality, value => preferences.Quality = value);
    }

    private void AddSection(string title, (string Key, string Label)[] choices, string selected, Action<string> update, bool persist = true)
    {
        if (options.Items.Count > 0) options.Items.Add(new MenuFlyoutSeparator());
        options.Items.Add(new MenuFlyoutItem { Text = title, Style = (Style)Application.Current.Resources["MenuSectionHeaderStyle"] });
        foreach (var (key, label) in choices)
        {
            ToggleMenuFlyoutItem item = new() { Text = label, IsChecked = key == selected };
            item.Click += (_, _) => { update(key); if (persist) { RefreshDescription(); PreferencesChanged?.Invoke(this, preferences.Copy()); } };
            options.Items.Add(item);
        }
    }

    private void RefreshDescription()
    {
        string destination = preferences.Destination switch { "clipboard" => "Clipboard", "location" => "Custom Location",
            "file" => Path.GetFileNameWithoutExtension(preferences.FilePath) ?? "Drawing", _ => "New Excalidraw File" };
        string format = preferences.Format == "raw" ? "Raw" : preferences.Format.ToUpperInvariant();
        string quality = preferences.Quality switch { "original" => "Original", "compact" => "Compact", _ => "Balanced" };
        ShowStatus($"Save to {destination} as {format} ({quality})");
    }

    private void Reposition()
    {
        if (dragStart is not null || Parent is not FrameworkElement parent || ActualWidth <= 0 || parent.ActualHeight <= 0) return;
        double centerX = placement?.X * parent.ActualWidth ?? parent.ActualWidth / 2;
        double centerY = placement?.Y * parent.ActualHeight ?? parent.ActualHeight - 200;
        MoveTo(centerX - ActualWidth / 2, centerY - ActualHeight / 2);
    }

    private void MoveTo(double x, double y)
    {
        if (Parent is not FrameworkElement parent) return;
        Margin = new Thickness(Math.Clamp(x, 12, Math.Max(12, parent.ActualWidth - ActualWidth - 12)),
            Math.Clamp(y, 12, Math.Max(12, parent.ActualHeight - ActualHeight - 12)), 0, 0);
    }

    private void Drag_Pressed(object sender, PointerRoutedEventArgs args)
    {
        for (DependencyObject? source = args.OriginalSource as DependencyObject; source is not null && source != ToolbarCard; source = VisualTreeHelper.GetParent(source))
            if (source is ButtonBase or ScrollViewer) return;
        if (busy || Parent is not UIElement parent || !args.GetCurrentPoint(DragHandle).Properties.IsLeftButtonPressed) return;
        dragStart = args.GetCurrentPoint(parent).Position; dragOrigin = Margin;
        ToolbarCard.CapturePointer(args.Pointer); args.Handled = true;
    }
    private void Drag_Moved(object sender, PointerRoutedEventArgs args)
    {
        if (dragStart is not { } start || Parent is not UIElement parent) return;
        Point point = args.GetCurrentPoint(parent).Position;
        MoveTo(dragOrigin.Left + point.X - start.X, dragOrigin.Top + point.Y - start.Y); args.Handled = true;
    }
    private void Drag_Released(object sender, PointerRoutedEventArgs args)
    {
        if (dragStart is null) return;
        dragStart = null; ToolbarCard.ReleasePointerCapture(args.Pointer);
        if (Parent is FrameworkElement parent && parent.ActualWidth > 0 && parent.ActualHeight > 0)
        {
            placement = new((Margin.Left + ActualWidth / 2) / parent.ActualWidth, (Margin.Top + ActualHeight / 2) / parent.ActualHeight);
            PlacementChanged?.Invoke(this, placement);
        }
        RestoreCanvasFocus?.Invoke(this, EventArgs.Empty); args.Handled = true;
    }
    private void Drag_Canceled(object sender, PointerRoutedEventArgs args) { dragStart = null; ToolbarCard.ReleasePointerCapture(args.Pointer); }
    private void Lock_Click(object sender, RoutedEventArgs args) => LockRequested?.Invoke(this, EventArgs.Empty);
    private void Clear_Click(object sender, RoutedEventArgs args) => ClearRequested?.Invoke(this, EventArgs.Empty);
    private void Freeze_Click(object sender, RoutedEventArgs args) => FreezeRequested?.Invoke(this, EventArgs.Empty);
    private void Save_Click(object sender, RoutedEventArgs args) => SaveRequested?.Invoke(this, EventArgs.Empty);
    private void Close_Click(object sender, RoutedEventArgs args) => CloseRequested?.Invoke(this, EventArgs.Empty);
}
