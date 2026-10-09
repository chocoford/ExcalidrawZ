using ExcalidrawZ.App.ViewModels;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Foundation;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private readonly Dictionary<NavigationViewItem, Storyboard> sidebarReorderAnimations = new();

    private void ApplySidebarDocumentOrder(string groupPath, IReadOnlyList<string> paths)
    {
        if (!groupNavigationItems.TryGetValue(groupPath, out NavigationViewItem? group)) return;
        List<NavigationViewItem> rows = group.MenuItems.OfType<NavigationViewItem>()
            .Where(item => item.DataContext is SidebarDocumentItem).ToList();
        List<NavigationViewItem> ordered = paths
            .Select(path => documentNavigationItems.GetValueOrDefault(path))
            .OfType<NavigationViewItem>().Where(rows.Contains).ToList();
        if (ordered.Count != rows.Count || ordered.SequenceEqual(rows)) return;

        Dictionary<NavigationViewItem, double> positions = new();
        if (AreSystemAnimationsEnabled())
        {
            foreach (NavigationViewItem row in rows.Where(row => row.IsLoaded && row.ActualHeight > 0))
                positions[row] = row.TransformToVisual(ShellNavigationView).TransformPoint(new Point()).Y;
        }
        StopSidebarReorderAnimations();

        object? selected = ShellNavigationView.SelectedItem;
        int start = group.MenuItems.IndexOf(rows[0]);
        for (int index = 0; index < ordered.Count; index++)
        {
            NavigationViewItem row = ordered[index];
            int destination = start + index;
            if (ReferenceEquals(group.MenuItems[destination], row)) continue;
            if (ReferenceEquals(row, sidebarDraggedDocumentItem))
            {
                // Keep the native drag source attached while arranging the rows around it.
                while (!ReferenceEquals(group.MenuItems[destination], row))
                {
                    NavigationViewItem displaced = (NavigationViewItem)group.MenuItems[destination];
                    int finalIndex = start + ordered.IndexOf(displaced);
                    group.MenuItems.Remove(displaced);
                    group.MenuItems.Insert(finalIndex, displaced);
                }
                continue;
            }
            group.MenuItems.Remove(row);
            group.MenuItems.Insert(destination, row);
        }
        if (selected is not null) ShellNavigationView.SelectedItem = selected;
        ShellNavigationView.UpdateLayout();

        // Animate retained rows from their previous on-screen positions to the new layout.
        foreach ((NavigationViewItem row, double previousY) in positions)
        {
            if (!row.IsLoaded || row.ActualHeight <= 0) continue;
            double offset = previousY - row.TransformToVisual(ShellNavigationView).TransformPoint(new Point()).Y;
            if (Math.Abs(offset) < 0.5) continue;
            TranslateTransform transform = row.RenderTransform as TranslateTransform ?? new TranslateTransform();
            row.RenderTransform = transform;
            transform.Y = offset;
            DoubleAnimation movement = new()
            {
                From = offset,
                To = 0,
                Duration = TimeSpan.FromMilliseconds(180),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            };
            Storyboard.SetTarget(movement, transform);
            Storyboard.SetTargetProperty(movement, nameof(TranslateTransform.Y));
            Storyboard animation = new();
            animation.Children.Add(movement);
            sidebarReorderAnimations[row] = animation;
            animation.Completed += (_, _) =>
            {
                if (sidebarReorderAnimations.GetValueOrDefault(row) != animation) return;
                sidebarReorderAnimations.Remove(row);
                animation.Stop();
                transform.Y = 0;
            };
            animation.Begin();
        }
    }

    private void StopSidebarReorderAnimations()
    {
        foreach ((NavigationViewItem row, Storyboard animation) in sidebarReorderAnimations)
        {
            animation.Stop();
            if (row.RenderTransform is TranslateTransform transform) transform.Y = 0;
        }
        sidebarReorderAnimations.Clear();
    }
}
