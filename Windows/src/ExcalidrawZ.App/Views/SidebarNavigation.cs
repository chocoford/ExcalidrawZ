using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace ExcalidrawZ.App.Views;

internal static class SidebarNavigation
{
    internal static void AlignFooterInsets(NavigationView sidebar, FrameworkElement footer)
    {
        if (sidebar.ActualHeight <= 0 || footer.ActualHeight <= 0) return;
        var bounds = footer.TransformToVisual(sidebar).TransformBounds(new(0, 0, footer.ActualWidth, footer.ActualHeight));
        // NavigationView's own bottom inset varies with its host layout. Add
        // only the missing space, so the right and bottom clearances match.
        double nativeBottom = Math.Max(0, sidebar.ActualHeight - bounds.Bottom - footer.Margin.Bottom);
        double inset = Math.Max(8, nativeBottom);
        Thickness margin = new(footer.Margin.Left, footer.Margin.Top, inset, inset - nativeBottom);
        if (Math.Abs(margin.Right - footer.Margin.Right) > 0.1 || Math.Abs(margin.Bottom - footer.Margin.Bottom) > 0.1) footer.Margin = margin;
    }

    internal static void SelectPage(NavigationView sidebar, ToggleButton settingsButton, object? selected, bool settingsActive)
    {
        settingsButton.IsChecked = settingsActive;
        // A custom gear still needs a real native navigation destination. A
        // null SelectedItem can leave the internal selection indicator on Home.
        sidebar.SelectedItem = settingsActive ? sidebar.SettingsItem : selected;
    }

    internal static void ReconcileItems(
        IList<object> items, IReadOnlyList<NavigationViewItem> desired, object? selected)
    {
        HashSet<NavigationViewItem> retained = desired.ToHashSet();
        for (int index = items.Count - 1; index >= 0; index--)
        {
            if (items[index] is not NavigationViewItem row || !retained.Contains(row)) items.RemoveAt(index);
        }
        for (int index = 0; index < desired.Count; index++)
        {
            NavigationViewItem row = desired[index];
            if (index < items.Count && ReferenceEquals(items[index], row)) continue;
            PlaceItem(items, row, index, selected);
        }
    }

    internal static void PlaceItem(IList<object> items, NavigationViewItem item, int index, object? selected)
    {
        int current = items.IndexOf(item);
        if (current == index) return;
        if (current >= 0 && ReferenceEquals(item, selected))
        {
            // Move siblings across the selected row so WinUI can retain its selection indicator.
            int step = current < index ? 1 : -1;
            while (current != index)
            {
                object sibling = items[current + step];
                items.RemoveAt(current + step);
                items.Insert(current, sibling);
                current += step;
            }
            return;
        }
        if (current >= 0) items.RemoveAt(current);
        items.Insert(index, item);
    }

    internal static bool Reveal(NavigationView sidebar, NavigationViewItem target, bool focus = false)
    {
        List<NavigationViewItem> ancestors = [];
        if (!FindAncestors(sidebar.MenuItems, target, ancestors)) return false;
        foreach (NavigationViewItem ancestor in ancestors) ancestor.IsExpanded = true;
        // NavigationView needs the expanded containers before it can select a nested row.
        sidebar.UpdateLayout();
        sidebar.SelectedItem = target;
        if (focus)
        {
            // Let the expanded row load and the creation dialog restore focus before moving it.
            sidebar.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                if (!sidebar.IsPaneOpen || !target.IsLoaded || !ReferenceEquals(sidebar.SelectedItem, target)) return;
                target.StartBringIntoView();
                if (target.XamlRoot?.ContentIslandEnvironment is { } environment &&
                    InputActivationListener.GetForWindowId(environment.AppWindowId)?.State == InputActivationState.Activated)
                    target.Focus(FocusState.Programmatic);
            });
        }
        return true;
    }

    private static bool FindAncestors(IList<object> items, NavigationViewItem target, List<NavigationViewItem> ancestors)
    {
        foreach (NavigationViewItem item in items.OfType<NavigationViewItem>())
        {
            if (ReferenceEquals(item, target)) return true;
            ancestors.Add(item);
            if (FindAncestors(item.MenuItems, target, ancestors)) return true;
            ancestors.RemoveAt(ancestors.Count - 1);
        }
        return false;
    }
}
