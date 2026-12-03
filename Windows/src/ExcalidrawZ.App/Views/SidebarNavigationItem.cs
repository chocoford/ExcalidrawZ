using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace ExcalidrawZ.App.Views;

/// <summary>Activates the row separately from the native chevron's expand/collapse action.</summary>
public class SidebarNavigationItem : NavigationViewItem
{
    private UIElement? rowSurface;
    internal bool HasRowInputSurface => rowSurface is not null;

    public event EventHandler? RowInvoked;
    internal Action<SidebarNavigationItem, DragStartingEventArgs>? RowDragStarting { get; set; }
    internal Action<SidebarNavigationItem, DragEventArgs, bool>? RowDragOver { get; set; }
    internal Action<SidebarNavigationItem, DragEventArgs, bool>? RowDropped { get; set; }
    internal Action? RowDragEnded { get; set; }
    internal Action? RowDragLeft { get; set; }

    /// <summary>Section headers toggle their branch without selecting or navigating.</summary>
    public bool ExpandsOnRowInvoke { get; set; }

    public SidebarNavigationItem() => PreviewKeyDown += Row_PreviewKeyDown;

    protected override void OnApplyTemplate()
    {
        if (rowSurface is not null)
        {
            rowSurface.PointerPressed -= Row_PointerPressed;
            rowSurface.Tapped -= Row_Tapped;
            rowSurface.DragStarting -= StartRowDrag;
            rowSurface.DragOver -= DragOverRow;
            rowSurface.Drop -= DropOnRow;
            rowSurface.DropCompleted -= EndRowDrag;
            rowSurface.DragLeave -= LeaveRowDrag;
        }
        base.OnApplyTemplate();
        rowSurface = null;
        if (GetTemplateChild("NavigationViewItemPresenter") is Control presenter)
        {
            presenter.ApplyTemplate();
            // Handle the presenter's visual root before the presenter's native
            // pointer handler can couple row activation to expansion.
            if (VisualTreeHelper.GetChildrenCount(presenter) > 0)
                rowSurface = VisualTreeHelper.GetChild(presenter, 0) as UIElement;
        }
        if (rowSurface is not null)
        {
            rowSurface.PointerPressed += Row_PointerPressed;
            rowSurface.Tapped += Row_Tapped;
            if (RowDragStarting is not null)
            {
                rowSurface.CanDrag = true;
                rowSurface.AllowDrop = true;
                rowSurface.DragStarting += StartRowDrag;
                rowSurface.DragOver += DragOverRow;
                rowSurface.Drop += DropOnRow;
                rowSurface.DropCompleted += EndRowDrag;
                rowSurface.DragLeave += LeaveRowDrag;
            }
        }
    }

    private void StartRowDrag(UIElement sender, DragStartingEventArgs args) => RowDragStarting?.Invoke(this, args);
    private void EndRowDrag(UIElement sender, DropCompletedEventArgs args) => RowDragEnded?.Invoke();
    private void LeaveRowDrag(object sender, DragEventArgs args) => RowDragLeft?.Invoke();
    private void DragOverRow(object sender, DragEventArgs args) => RowDragOver?.Invoke(this, args, IsBeforeRow(args));
    private void DropOnRow(object sender, DragEventArgs args) => RowDropped?.Invoke(this, args, IsBeforeRow(args));
    private bool IsBeforeRow(DragEventArgs args) => rowSurface is FrameworkElement row && args.GetPosition(row).Y < row.ActualHeight / 2;

    private bool IsSeparateControl(object source)
    {
        for (DependencyObject? element = source as DependencyObject;
            element is not null && !ReferenceEquals(element, rowSurface) && !ReferenceEquals(element, this);
            element = VisualTreeHelper.GetParent(element))
        {
            if (element is ButtonBase or TextBox or NavigationViewItem ||
                element is FrameworkElement { Name: "ExpandCollapseChevron" }) return true;
        }
        return false;
    }

    private void Row_PointerPressed(object sender, PointerRoutedEventArgs args)
    {
        if (!IsEnabled || IsSeparateControl(args.OriginalSource) || !args.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        args.Handled = true;
    }

    private void Row_Tapped(object sender, TappedRoutedEventArgs args)
    {
        if (!IsEnabled || IsSeparateControl(args.OriginalSource)) return;
        args.Handled = true;
        if (IsTabStop) Focus(FocusState.Pointer);
        InvokeRow();
    }

    private void Row_PreviewKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key is not (VirtualKey.Enter or VirtualKey.Space) || IsSeparateControl(args.OriginalSource)) return;
        args.Handled = true;
        InvokeRow();
    }

    internal void InvokeRow()
    {
        if (!IsEnabled) return;
        if (ExpandsOnRowInvoke) { IsExpanded = !IsExpanded; return; }
        if (SelectsOnInvoked) IsSelected = true;
        RowInvoked?.Invoke(this, EventArgs.Empty);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new SidebarNavigationItemAutomationPeer(this);

    private sealed class SidebarNavigationItemAutomationPeer(SidebarNavigationItem owner)
        : NavigationViewItemAutomationPeer(owner), IInvokeProvider
    {
        protected override object GetPatternCore(PatternInterface patternInterface) =>
            patternInterface == PatternInterface.Invoke ? this : base.GetPatternCore(patternInterface);

        public void Invoke() => owner.InvokeRow();
    }
}
