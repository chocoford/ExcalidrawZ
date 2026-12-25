using System.Globalization;
using ExcalidrawZ.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace ExcalidrawZ.App.Views;

public sealed partial class FileHomeItemView : UserControl
{
    private const double HoverOverlayOpacity = 0.065;
    private const double PressedOverlayOpacity = 0.11;
    private const double PressedScale = 0.985;

    private bool isPointerOver;
    private TextBlock? subtitleMeasure;

    public static readonly DependencyProperty DocumentProperty = DependencyProperty.Register(
        nameof(Document),
        typeof(SidebarDocumentItem),
        typeof(FileHomeItemView),
        new PropertyMetadata(null));

    public static readonly DependencyProperty SubtitleProperty = DependencyProperty.Register(
        nameof(Subtitle),
        typeof(string),
        typeof(FileHomeItemView),
        new PropertyMetadata(string.Empty, Subtitle_Changed));

    public static readonly DependencyProperty TrimSubtitleInMiddleProperty = DependencyProperty.Register(
        nameof(TrimSubtitleInMiddle), typeof(bool), typeof(FileHomeItemView), new PropertyMetadata(false, Subtitle_Changed));

    public static readonly DependencyProperty PlaceholderGlyphProperty = DependencyProperty.Register(
        nameof(PlaceholderGlyph), typeof(string), typeof(FileHomeItemView), new PropertyMetadata("\uE8A5"));

    public static readonly DependencyProperty IsInteractiveProperty = DependencyProperty.Register(
        nameof(IsInteractive), typeof(bool), typeof(FileHomeItemView), new PropertyMetadata(true, IsInteractive_Changed));

    public static readonly DependencyProperty RoomStatusProperty = DependencyProperty.Register(
        nameof(RoomStatus), typeof(CollaborationRoomStatus), typeof(FileHomeItemView),
        new PropertyMetadata(CollaborationRoomStatus.None, static (sender, _) => ((FileHomeItemView)sender).RefreshRoomStatus()));

    private static void IsInteractive_Changed(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is FileHomeItemView { CardButton: { } button })
            button.IsHitTestVisible = button.IsTabStop = (bool)args.NewValue;
    }

    public FileHomeItemView()
    {
        InitializeComponent();
        CardDetails.SizeChanged += (_, _) => RefreshSubtitle();
        RefreshSubtitle();
        ActualThemeChanged += (_, _) => RefreshRoomStatus();
        RefreshRoomStatus();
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
        get => (string?)GetValue(SubtitleProperty) ?? string.Empty;
        set => SetValue(SubtitleProperty, value);
    }

    public bool TrimSubtitleInMiddle
    {
        get => (bool)GetValue(TrimSubtitleInMiddleProperty);
        set => SetValue(TrimSubtitleInMiddleProperty, value);
    }

    private static void Subtitle_Changed(DependencyObject sender, DependencyPropertyChangedEventArgs args) =>
        ((FileHomeItemView)sender).RefreshSubtitle();

    private void RefreshSubtitle()
    {
        if (SubtitleText is null || CardDetails is null) return;
        string full = Subtitle;
        string visible = full;
        double width = CardDetails.ActualWidth - CardDetails.Padding.Left - CardDetails.Padding.Right;
        if (TrimSubtitleInMiddle && full.Length > 1 && width > 0)
        {
            var measure = subtitleMeasure ??= new TextBlock
            {
                Style = SubtitleText.Style,
                TextWrapping = TextWrapping.NoWrap,
                TextTrimming = TextTrimming.None,
            };
            if (SubtitleText.Language is { Length: > 0 } language) measure.Language = language;
            measure.FlowDirection = SubtitleText.FlowDirection;
            visible = MiddleEllipsis(full, Fits);

            bool Fits(string candidate)
            {
                measure.Text = candidate;
                measure.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                return measure.DesiredSize.Width <= width;
            }
        }
        SubtitleText.Text = visible;
        ToolTipService.SetToolTip(SubtitleText, visible == full ? null : full);
        AutomationProperties.SetName(SubtitleText, visible == full ? string.Empty : full);
    }

    private static string MiddleEllipsis(string text, Func<string, bool> fits)
    {
        if (fits(text)) return text;

        int[] boundaries = StringInfo.ParseCombiningCharacters(text);
        int low = 1, high = boundaries.Length - 1;
        string best = "…";
        while (low <= high)
        {
            int kept = low + (high - low) / 2;
            int endCount = kept / 2;
            int end = endCount == 0 ? text.Length : boundaries[^endCount];
            string candidate = string.Concat(text.AsSpan(0, boundaries[kept - endCount]), "…", text.AsSpan(end));
            if (fits(candidate))
            {
                best = candidate;
                low = kept + 1;
            }
            else high = kept - 1;
        }
        return best;
    }

    public string PlaceholderGlyph
    {
        get => (string)GetValue(PlaceholderGlyphProperty);
        set => SetValue(PlaceholderGlyphProperty, value);
    }

    public CollaborationRoomStatus RoomStatus
    {
        get => (CollaborationRoomStatus)GetValue(RoomStatusProperty);
        set => SetValue(RoomStatusProperty, value);
    }

    private void RefreshRoomStatus()
    {
        if (RoomStatusDot is null) return;
        var (brush, textKey) = RoomStatus switch
        {
            CollaborationRoomStatus.Idle => ("TextFillColorTertiaryBrush", "RoomDisconnected_303f65e"),
            CollaborationRoomStatus.Loading => ("SystemFillColorCautionBrush", "LoadingCollaborationCanvas_0dd3cab"),
            CollaborationRoomStatus.Ready => ("SystemFillColorSuccessBrush", "CollaborationRoomReady"),
            CollaborationRoomStatus.Failed => ("SystemFillColorCriticalBrush", "Failed_031a8f0"),
            _ => (null, null),
        };
        RoomStatusDot.Visibility = brush is null ? Visibility.Collapsed : Visibility.Visible;
        RoomStatusDot.Fill = brush is null ? null : (Brush)Application.Current.Resources[brush];
        string? status = textKey is null ? null : AppText.Get(textKey);
        ToolTipService.SetToolTip(CardButton, status);
        AutomationProperties.SetItemStatus(CardButton, status ?? string.Empty);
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
