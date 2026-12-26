using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Core;
using CanvasPanel = Microsoft.UI.Xaml.Controls.Canvas;

namespace ExcalidrawZ.App.Views;

/// <summary>Selection and activation for file cards. The page supplies each file's actions.</summary>
public sealed class FileHomeCardGrid : GridView
{
    private readonly CanvasPanel marqueeLayer = new() { IsHitTestVisible = false };
    private readonly Border marquee = new() { BorderThickness = new Thickness(1), Opacity = 0.26, Visibility = Visibility.Collapsed };
    private readonly PointerEventHandler pointerPressed;
    private readonly PointerEventHandler pointerMoved;
    private readonly PointerEventHandler pointerReleased;
    private readonly PointerEventHandler pointerLost;
    private Grid? cardSurface;
    private UIElement? pointerSurface;
    private Pointer? marqueePointer;
    private Point marqueeStart;
    private HashSet<object> initialSelection = [];
    private bool extendsSelection;
    private bool togglesSelection;

    internal event Action<object, GridViewItem>? OpenRequested;
    internal Func<object, MenuFlyout?>? CreateCardMenu { get; set; }
    internal Func<bool>? CanInteract { get; set; }
    private bool CanUseCards => IsEnabled && (CanInteract?.Invoke() ?? true);

    public FileHomeCardGrid()
    {
        SelectionMode = ListViewSelectionMode.Extended;
        IsMultiSelectCheckBoxEnabled = false;
        pointerPressed = Background_PointerPressed;
        pointerMoved = Background_PointerMoved;
        pointerReleased = Background_PointerReleased;
        pointerLost = Background_PointerLost;
        AddHandler(DoubleTappedEvent, new DoubleTappedEventHandler(Card_DoubleTapped), handledEventsToo: true);
        ContextRequested += Card_ContextRequested;
        PreviewKeyDown += Card_PreviewKeyDown;
        Loaded += Grid_Loaded;
        Unloaded += Grid_Unloaded;
    }

    private void Grid_Loaded(object sender, RoutedEventArgs args)
    {
        if (pointerSurface is not null || Parent is not Grid surface) return;
        cardSurface = surface;
        pointerSurface = Ancestor<ScrollViewer>(VisualTreeHelper.GetParent(surface)) ?? (UIElement)surface;
        var brush = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];
        marquee.BorderBrush = marquee.Background = brush;
        marqueeLayer.Children.Add(marquee);
        surface.Children.Add(marqueeLayer);
        pointerSurface.AddHandler(PointerPressedEvent, pointerPressed, handledEventsToo: true);
        pointerSurface.AddHandler(PointerMovedEvent, pointerMoved, handledEventsToo: true);
        pointerSurface.AddHandler(PointerReleasedEvent, pointerReleased, handledEventsToo: true);
        pointerSurface.AddHandler(PointerCaptureLostEvent, pointerLost, handledEventsToo: true);
        pointerSurface.AddHandler(PointerCanceledEvent, pointerLost, handledEventsToo: true);
    }

    private void Grid_Unloaded(object sender, RoutedEventArgs args)
    {
        EndMarquee(releasePointer: true);
        if (pointerSurface is not { } surface) return;
        surface.RemoveHandler(PointerPressedEvent, pointerPressed);
        surface.RemoveHandler(PointerMovedEvent, pointerMoved);
        surface.RemoveHandler(PointerReleasedEvent, pointerReleased);
        surface.RemoveHandler(PointerCaptureLostEvent, pointerLost);
        surface.RemoveHandler(PointerCanceledEvent, pointerLost);
        cardSurface?.Children.Remove(marqueeLayer);
        marqueeLayer.Children.Clear();
        pointerSurface = null;
        cardSurface = null;
    }

    private void Card_DoubleTapped(object sender, DoubleTappedRoutedEventArgs args)
    {
        if (ModifierDown(VirtualKey.Control) || ModifierDown(VirtualKey.Shift)) return;
        if (RequestOpen(Ancestor<GridViewItem>(args.OriginalSource))) args.Handled = true;
    }

    private void Card_PreviewKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (!CanUseCards) return;
        if (args.Key == VirtualKey.Enter && SelectedItems.Count == 1)
            args.Handled = RequestOpen(ContainerFromItem(SelectedItems[0]) as GridViewItem);
        else if (args.Key == VirtualKey.A && ModifierDown(VirtualKey.Control))
        {
            SelectAll();
            args.Handled = true;
        }
    }

    private bool RequestOpen(GridViewItem? container)
    {
        if (!CanUseCards || OpenRequested is not { } open || container is null || IndexFromContainer(container) < 0) return false;
        open(ItemFromContainer(container), container);
        return true;
    }

    private void Card_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        if (!CanUseCards) return;
        args.Handled = true;
        bool hasPosition = args.TryGetPosition(this, out Point position);
        object? source = hasPosition ? args.OriginalSource : XamlRoot is { } root ? FocusManager.GetFocusedElement(root) : null;
        if (Ancestor<GridViewItem>(source) is not { } container || IndexFromContainer(container) < 0) return;
        object item = ItemFromContainer(container);
        if (!SelectedItems.Contains(item))
        {
            SelectedItems.Clear();
            SelectedItems.Add(item);
        }
        if ((CreateCardMenu?.Invoke(item) ?? ContextFlyout as MenuFlyout) is not { } menu) return;
        if (hasPosition) menu.ShowAt(this, new FlyoutShowOptions { Position = position });
        else menu.ShowAt(container);
    }

    private void Background_PointerPressed(object sender, PointerRoutedEventArgs args)
    {
        if (!CanUseCards || marqueePointer is not null || cardSurface is not { } layout || pointerSurface is not { } surface ||
            args.Pointer.PointerDeviceType != PointerDeviceType.Mouse ||
            !args.GetCurrentPoint(layout).Properties.IsLeftButtonPressed) return;

        for (var element = args.OriginalSource as DependencyObject; element is not null && element != surface;
            element = VisualTreeHelper.GetParent(element))
        {
            if (element is GridViewItem or ButtonBase or ScrollBar or BreadcrumbBar) return;
        }
        if (!surface.CapturePointer(args.Pointer)) return;

        marqueePointer = args.Pointer;
        marqueeStart = args.GetCurrentPoint(layout).Position;
        togglesSelection = ModifierDown(VirtualKey.Control);
        extendsSelection = togglesSelection || ModifierDown(VirtualKey.Shift);
        initialSelection = extendsSelection ? SelectedItems.ToHashSet() : [];
        args.Handled = true;
    }

    private void Background_PointerMoved(object sender, PointerRoutedEventArgs args)
    {
        if (marqueePointer?.PointerId != args.Pointer.PointerId) return;
        UpdateMarquee(args);
        args.Handled = true;
    }

    private void Background_PointerReleased(object sender, PointerRoutedEventArgs args)
    {
        if (marqueePointer?.PointerId != args.Pointer.PointerId ||
            cardSurface is not { } layout || args.GetCurrentPoint(layout).Properties.IsLeftButtonPressed) return;
        UpdateMarquee(args);
        if (CanUseCards && marquee.Visibility == Visibility.Collapsed && !extendsSelection) SelectedItems.Clear();
        EndMarquee(releasePointer: true);
        args.Handled = true;
    }

    private void Background_PointerLost(object sender, PointerRoutedEventArgs args)
    {
        if (marqueePointer?.PointerId == args.Pointer.PointerId) EndMarquee(releasePointer: false);
    }

    private void UpdateMarquee(PointerRoutedEventArgs args)
    {
        if (!CanUseCards) return;
        if (cardSurface is not { } layout || ItemsPanelRoot is not { } panel) return;
        Point position = args.GetCurrentPoint(layout).Position;
        double dx = position.X - marqueeStart.X, dy = position.Y - marqueeStart.Y;
        if (marquee.Visibility == Visibility.Collapsed && dx * dx + dy * dy < 16) return;
        Rect area = new(Math.Min(marqueeStart.X, position.X), Math.Min(marqueeStart.Y, position.Y),
            Math.Max(1, Math.Abs(dx)), Math.Max(1, Math.Abs(dy)));

        CanvasPanel.SetLeft(marquee, area.Left);
        CanvasPanel.SetTop(marquee, area.Top);
        marquee.Width = area.Width;
        marquee.Height = area.Height;
        marquee.Visibility = Visibility.Visible;

        List<object> hits = [];
        foreach (var container in panel.Children.OfType<GridViewItem>())
        {
            if (IndexFromContainer(container) < 0) continue;
            var bounds = container.TransformToVisual(layout).TransformBounds(new Rect(0, 0, container.ActualWidth, container.ActualHeight));
            if (area.Left < bounds.Right && area.Right > bounds.Left && area.Top < bounds.Bottom && area.Bottom > bounds.Top)
                hits.Add(ItemFromContainer(container));
        }
        var selected = BuildMarqueeSelection(initialSelection, hits, togglesSelection);
        foreach (object item in SelectedItems.ToArray())
            if (!selected.Remove(item)) SelectedItems.Remove(item);
        foreach (object item in selected) SelectedItems.Add(item);
    }

    internal static HashSet<object> BuildMarqueeSelection(IEnumerable<object> initial, IEnumerable<object> hits, bool toggle)
    {
        HashSet<object> selected = new(initial);
        if (toggle) selected.SymmetricExceptWith(hits);
        else selected.UnionWith(hits);
        return selected;
    }

    private void EndMarquee(bool releasePointer)
    {
        var pointer = marqueePointer;
        marqueePointer = null;
        initialSelection.Clear();
        marquee.Visibility = Visibility.Collapsed;
        if (releasePointer && pointer is not null) pointerSurface?.ReleasePointerCapture(pointer);
    }

    private static bool ModifierDown(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    private static T? Ancestor<T>(object? source) where T : DependencyObject
    {
        for (var node = source as DependencyObject; node is not null; node = VisualTreeHelper.GetParent(node))
            if (node is T result) return result;
        return null;
    }
}
