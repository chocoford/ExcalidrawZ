using ExcalidrawZ.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace ExcalidrawZ.App.Views;

public sealed partial class FileHomeItemView : UserControl
{
    private const double HoverOverlayOpacity = 0.065;
    private const double PressedOverlayOpacity = 0.11;
    private const double PressedScale = 0.985;

    private bool isPointerOver;

    public static readonly DependencyProperty DocumentProperty = DependencyProperty.Register(
        nameof(Document),
        typeof(SidebarDocumentItem),
        typeof(FileHomeItemView),
        new PropertyMetadata(null));

    public static readonly DependencyProperty SubtitleProperty = DependencyProperty.Register(
        nameof(Subtitle),
        typeof(string),
        typeof(FileHomeItemView),
        new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty PlaceholderGlyphProperty = DependencyProperty.Register(
        nameof(PlaceholderGlyph), typeof(string), typeof(FileHomeItemView), new PropertyMetadata("\uE8A5"));

    public static readonly DependencyProperty IsInteractiveProperty = DependencyProperty.Register(
        nameof(IsInteractive), typeof(bool), typeof(FileHomeItemView), new PropertyMetadata(true, IsInteractive_Changed));

    private static void IsInteractive_Changed(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is FileHomeItemView { CardButton: { } button })
            button.IsHitTestVisible = button.IsTabStop = (bool)args.NewValue;
    }

    public FileHomeItemView()
    {
        InitializeComponent();
    }

    public event EventHandler? Invoked;

    public event EventHandler? ContextMenuRequested;

    public FrameworkElement TransitionSource => CoverSurface;

    public SidebarDocumentItem? Document
    {
        get => (SidebarDocumentItem?)GetValue(DocumentProperty);
        set => SetValue(DocumentProperty, value);
    }

    public string Subtitle
    {
        get => (string)GetValue(SubtitleProperty);
        set => SetValue(SubtitleProperty, value);
    }

    public string PlaceholderGlyph
    {
        get => (string)GetValue(PlaceholderGlyphProperty);
        set => SetValue(PlaceholderGlyphProperty, value);
    }

    /// <summary>Let a native selection container own input while sharing the file card presentation.</summary>
    public bool IsInteractive
    {
        get => (bool)GetValue(IsInteractiveProperty);
        set => SetValue(IsInteractiveProperty, value);
    }

    private void Root_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        isPointerOver = true;
        ShowPointerOverFeedback();
    }

    private void Root_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        isPointerOver = false;
        ClearInteractionFeedback();
    }

    private void Root_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        HoverOverlay.Opacity = 0;
        PressedOverlay.Opacity = PressedOverlayOpacity;
        CardScale.ScaleX = PressedScale;
        CardScale.ScaleY = PressedScale;
    }

    private void Root_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (isPointerOver)
        {
            ShowPointerOverFeedback();
        }
        else
        {
            ClearInteractionFeedback();
        }
    }

    private void CardButton_Click(object sender, RoutedEventArgs e)
    {
        Invoked?.Invoke(this, EventArgs.Empty);
    }

    private void CardButton_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        args.Handled = true;
        ContextMenuRequested?.Invoke(this, EventArgs.Empty);
    }

    private void Root_PointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        ClearInteractionFeedback();
    }

    private void Root_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (isPointerOver)
        {
            ShowPointerOverFeedback();
        }
        else
        {
            ClearInteractionFeedback();
        }
    }

    private void ShowPointerOverFeedback()
    {
        HoverOverlay.Opacity = HoverOverlayOpacity;
        PressedOverlay.Opacity = 0;
        CardScale.ScaleX = 1;
        CardScale.ScaleY = 1;
    }

    private void ClearInteractionFeedback()
    {
        HoverOverlay.Opacity = 0;
        PressedOverlay.Opacity = 0;
        CardScale.ScaleX = 1;
        CardScale.ScaleY = 1;
    }
}
