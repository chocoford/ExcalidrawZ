using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using ExcalidrawZ.Domain.Presentation;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;

namespace ExcalidrawZ.App.Views;

public sealed record PresentationFrame(string Id, string Title, string RenderKey);

public sealed partial class PresentationPanel : UserControl
{
    private const string DragFormat = "ExcalidrawZ.PresentationSlide";
    private readonly string dragScope = Guid.NewGuid().ToString();
    private readonly ObservableCollection<PresentationSlideItem> items = [];
    private bool canEdit;
    public event EventHandler<PresentationConfiguration>? ConfigurationChanged;
    public event EventHandler? RefreshRequested;
    public IReadOnlyList<PresentationSlideItem> Slides => items;
    public string? SelectedSlideId => (SlidesList.SelectedItem as PresentationSlideItem)?.Page.FrameId;
    public PresentationConfiguration Configuration => new() { Pages = items.Select(item => item.Page).ToArray() };

    public PresentationPanel() { InitializeComponent(); SlidesList.ItemsSource = items; }
    public void ShowError(string message)
    {
        ErrorBar.Message = message; ErrorBar.IsOpen = true;
        LoadingRing.IsActive = false; LoadingRing.Visibility = Visibility.Collapsed;
        if (items.Count == 0) { EmptyText.Text = AppText.Get("CouldNotLoadPresentation_c7bb8eb"); EmptyState.Visibility = Visibility.Visible; RetryButton.Visibility = Visibility.Visible; }
    }
    public void SetLoading(bool clear)
    {
        if (clear) items.Clear();
        canEdit = !clear && items.Count > 0;
        LoadingRing.IsActive = items.Count == 0;
        LoadingRing.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyState.Visibility = Visibility.Collapsed;
        SlidesList.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
    public void Clear(bool hasCanvas)
    {
        items.Clear(); canEdit = false;
        LoadingRing.IsActive = false; LoadingRing.Visibility = Visibility.Collapsed;
        EmptyText.Text = hasCanvas ? AppText.Get("NoFrames_4ed79b8") : AppText.Get("OpenADrawingToView_9112a2c");
        EmptyState.Visibility = Visibility.Visible; SlidesList.Visibility = Visibility.Collapsed;
        RetryButton.Visibility = Visibility.Collapsed; ErrorBar.IsOpen = false;
    }
    public void SetSlides(IReadOnlyList<PresentationFrame> frames, PresentationConfiguration configuration, string theme)
    {
        string? selected = SelectedSlideId;
        var byId = items.ToDictionary(item => item.Page.FrameId);
        var frameById = frames.ToDictionary(frame => frame.Id);
        for (int index = 0; index < configuration.Pages.Count; index++)
        {
            var page = configuration.Pages[index];
            var frame = frameById[page.FrameId];
            if (!byId.TryGetValue(page.FrameId, out var item)) item = new(frame, page, theme);
            item.Frame = frame; item.Page = page; item.Theme = theme; item.Number = index + 1;
            int oldIndex = items.IndexOf(item);
            if (oldIndex < 0) items.Insert(index, item); else if (oldIndex != index) items.Move(oldIndex, index);
        }
        while (items.Count > configuration.Pages.Count) items.RemoveAt(items.Count - 1);
        SlidesList.SelectedItem = items.FirstOrDefault(item => item.Page.FrameId == selected) ?? items.FirstOrDefault();
        canEdit = true; LoadingRing.IsActive = false; LoadingRing.Visibility = Visibility.Collapsed;
        EmptyText.Text = AppText.Get("NoFrames_4ed79b8"); EmptyState.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        SlidesList.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ErrorBar.IsOpen = false; RetryButton.Visibility = Visibility.Collapsed;
    }
    private void Changed()
    {
        if (!canEdit) return;
        for (int index = 0; index < items.Count; index++) items[index].Number = index + 1;
        ConfigurationChanged?.Invoke(this, Configuration);
    }
    private void RetryButton_Click(object sender, RoutedEventArgs args) => RefreshRequested?.Invoke(this, EventArgs.Empty);
    private void SlidesList_SelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        foreach (PresentationSlideItem item in args.RemovedItems) item.IsSelected = false;
        foreach (PresentationSlideItem item in args.AddedItems) item.IsSelected = true;
    }
    private void Preview_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (sender is Border { Child: Grid grid } && args.NewSize.Width > 0) grid.Height = args.NewSize.Width * 10 / 16;
    }
    private void TransitionButton_Click(object sender, RoutedEventArgs args)
    {
        if (sender is not Button { Tag: PresentationSlideItem item } button || !canEdit) return;
        SlidesList.SelectedItem = item;
        MenuFlyout menu = new();
        foreach (string transition in PresentationTransitions.All)
        {
            ToggleMenuFlyoutItem option = new() { Text = PresentationSlideItem.Label(transition), IsChecked = item.Page.Transition == transition };
            option.Click += (_, _) => { if (!canEdit || !items.Contains(item)) return; item.Page = item.Page with { Transition = transition }; Changed(); };
            menu.Items.Add(option);
        }
        menu.ShowAt(button);
    }
    private void DurationButton_Click(object sender, RoutedEventArgs args)
    {
        if (sender is not Button { Tag: PresentationSlideItem item } button || !canEdit) return;
        SlidesList.SelectedItem = item;
        StackPanel content = new() { Width = 230, Spacing = 12 };
        content.Children.Add(new TextBlock { Text = AppText.Get("TransitionDuration_e17611b"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        Slider slider = new() { Minimum = 0.1, Maximum = 3, StepFrequency = 0.1, Value = item.Page.TransitionDuration };
        slider.ValueChanged += (_, _) => { if (canEdit && items.Contains(item)) item.Page = item.Page with { TransitionDuration = slider.Value }; };
        content.Children.Add(slider);
        Flyout flyout = new() { Content = content };
        flyout.Closed += (_, _) => { if (items.Contains(item)) Changed(); };
        flyout.ShowAt(button);
    }
    private void PageOptionsButton_Click(object sender, RoutedEventArgs args)
    {
        if (sender is not Button { Tag: PresentationSlideItem item } button || !canEdit) return;
        SlidesList.SelectedItem = item;
        MenuFlyout menu = new();
        ToggleMenuFlyoutItem hidden = new() { Text = AppText.Get("HideFromPresentation_6fd96ce"), IsChecked = item.Page.IsHidden, Icon = new FontIcon { Glyph = "\uED1A" } };
        hidden.Click += (_, _) => { if (!canEdit || !items.Contains(item)) return; item.Page = item.Page with { IsHidden = !item.Page.IsHidden }; Changed(); };
        menu.Items.Add(hidden);
        MenuFlyoutItem notes = new() { Text = AppText.Get("SpeakerNotes_29e0947"), Icon = new FontIcon { Glyph = "\uE70B" } };
        notes.Click += (_, _) => ShowNotes(button, item);
        menu.Items.Add(notes);
        menu.Items.Add(new MenuFlyoutSeparator());
        foreach (int direction in new[] { -1, 1 })
        {
            int target = items.IndexOf(item) + direction;
            MenuFlyoutItem move = new() { Text = direction < 0 ? AppText.Get("MoveUp_c66feb5") : AppText.Get("MoveDown_40bb50d"), Icon = new FontIcon { Glyph = direction < 0 ? "\uE74A" : "\uE74B" }, IsEnabled = target >= 0 && target < items.Count };
            move.Click += (_, _) => { if (!canEdit) return; int source = items.IndexOf(item); int destination = source + direction; if (source >= 0 && destination >= 0 && destination < items.Count) { items.Move(source, destination); Changed(); } };
            menu.Items.Add(move);
        }
        menu.ShowAt(button);
    }
    private void ShowNotes(Button button, PresentationSlideItem item)
    {
        if (!canEdit || !items.Contains(item)) return;
        TextBox editor = new() { Header = AppText.Get("SpeakerNotes_29e0947"), Text = item.Page.SpeakerNotes, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Width = 240, Height = 180, MaxLength = 100000 };
        Flyout flyout = new() { Content = editor };
        // Persist each edit against the captured page/file, even if focus leaves during a file switch.
        editor.TextChanged += (_, _) => { if (!canEdit || !items.Contains(item)) return; item.Page = item.Page with { SpeakerNotes = editor.Text }; Changed(); };
        flyout.ShowAt(button);
    }
    private void Slide_PointerEntered(object sender, PointerRoutedEventArgs args) => SetTransitionHover(sender, true);
    private void Slide_PointerExited(object sender, PointerRoutedEventArgs args) => SetTransitionHover(sender, false);
    private void Slide_Unloaded(object sender, RoutedEventArgs args)
    {
        if (sender is StackPanel { Tag: PresentationSlideItem item }) { item.IsHovered = false; item.IsTransitionFocused = false; }
    }
    private void TransitionButton_GotFocus(object sender, RoutedEventArgs args) { if (sender is Button { Tag: PresentationSlideItem item }) item.IsTransitionFocused = true; }
    private void TransitionButton_LostFocus(object sender, RoutedEventArgs args) { if (sender is Button { Tag: PresentationSlideItem item }) item.IsTransitionFocused = false; }
    private static void SetTransitionHover(object sender, bool hovered)
    {
        if (sender is StackPanel { Tag: PresentationSlideItem item }) item.IsHovered = hovered;
    }
    private void SlidesList_DragItemsStarting(object sender, DragItemsStartingEventArgs args)
    {
        if (!canEdit) { args.Cancel = true; return; }
        args.Data.SetData(DragFormat, dragScope); args.Data.RequestedOperation = DataPackageOperation.Move;
    }
    private void SlidesList_DragOver(object sender, DragEventArgs args)
    {
        if (!canEdit || !args.DataView.Contains(DragFormat)) { args.AcceptedOperation = DataPackageOperation.None; args.Handled = true; }
    }
    private void SlidesList_DragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args)
    {
        if (args.DropResult == DataPackageOperation.Move) Changed();
    }
}

public sealed class PresentationSlideItem(PresentationFrame frame, PresentationPage page, string theme) : ObservableObject
{
    private PresentationFrame frame = frame;
    private PresentationPage page = page;
    private BitmapImage? preview;
    private int number;
    private bool isSelected;
    private bool isHovered;
    private bool isTransitionFocused;
    public string Theme { get; set; } = theme;
    public string? PreviewKey { get; set; }
    public PresentationFrame Frame { get => frame; set { if (SetProperty(ref frame, value)) OnPropertyChanged(nameof(Title)); } }
    public PresentationPage Page { get => page; set { if (SetProperty(ref page, value)) foreach (string name in new[] { nameof(TransitionLabel), nameof(DurationLabel), nameof(TransitionOpacity), nameof(IsTransitionInteractive), nameof(AddTransitionVisibility), nameof(ConfiguredTransitionVisibility), nameof(PageOpacity) }) OnPropertyChanged(name); } }
    public int Number { get => number; set => SetProperty(ref number, value); }
    public bool IsSelected { get => isSelected; set { if (SetProperty(ref isSelected, value)) OnPropertyChanged(nameof(SelectionVisibility)); } }
    public bool IsHovered { get => isHovered; set { if (SetProperty(ref isHovered, value)) NotifyTransitionInteraction(); } }
    public bool IsTransitionFocused { get => isTransitionFocused; set { if (SetProperty(ref isTransitionFocused, value)) NotifyTransitionInteraction(); } }
    public Visibility SelectionVisibility => IsSelected ? Visibility.Visible : Visibility.Collapsed;
    public string Title => Frame.Title;
    public BitmapImage? Preview { get => preview; set { if (SetProperty(ref preview, value)) { OnPropertyChanged(nameof(IsPreviewMissing)); OnPropertyChanged(nameof(PreviewLoadingVisibility)); } } }
    public bool IsPreviewMissing => Preview is null;
    public Visibility PreviewLoadingVisibility => IsPreviewMissing ? Visibility.Visible : Visibility.Collapsed;
    public double PageOpacity => Page.IsHidden ? 0.45 : 1;
    public bool IsTransitionInteractive => IsHovered || IsTransitionFocused || Page.Transition != "none";
    public double TransitionOpacity => IsTransitionInteractive ? 1 : 0;
    public Visibility AddTransitionVisibility => Page.Transition == "none" ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ConfiguredTransitionVisibility => Page.Transition == "none" ? Visibility.Collapsed : Visibility.Visible;
    public string TransitionLabel => Label(Page.Transition);
    public string DurationLabel => Page.TransitionDuration.ToString("0.0", CultureInfo.CurrentCulture) + " s";
    private void NotifyTransitionInteraction() { OnPropertyChanged(nameof(TransitionOpacity)); OnPropertyChanged(nameof(IsTransitionInteractive)); }
    public static string Label(string transition) => transition switch { "fade" => AppText.Get("Fade_9efb597"), "slide" => AppText.Get("Slide_6bb4c11"), "zoom" => AppText.Get("Zoom_509c517"), _ => AppText.Get("NoMargins") };
}
