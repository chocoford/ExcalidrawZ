using Microsoft.UI.Input;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.Graphics;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private XamlRoot? titleBarXamlRoot;
    private InputNonClientPointerSource? titleBarInput;
    private bool titleBarRegionsQueued;

    private void AppTitleBar_SizeChanged(object sender, SizeChangedEventArgs args) => QueueTitleBarRegions();
    private void AppMenuHost_SizeChanged(object sender, SizeChangedEventArgs args) => QueueTitleBarRegions();
    private void TitleBarControl_SizeChanged(object sender, SizeChangedEventArgs args) => QueueTitleBarRegions();
    private void TitleBarRoot_Changed(XamlRoot sender, XamlRootChangedEventArgs args) => QueueTitleBarRegions();

    private void QueueTitleBarRegions()
    {
        if (isDisposed || titleBarRegionsQueued || AppTitleBar?.IsLoaded != true) return;
        titleBarRegionsQueued = true;
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            titleBarRegionsQueued = false;
            if (isDisposed || AppTitleBar.XamlRoot is not { } root) return;
            if (!ReferenceEquals(titleBarXamlRoot, root))
            {
                if (titleBarXamlRoot is not null) titleBarXamlRoot.Changed -= TitleBarRoot_Changed;
                titleBarXamlRoot = root;
                root.Changed += TitleBarRoot_Changed;
            }
            double scale = root.RasterizationScale;
            double left = AppWindow.TitleBar.LeftInset / scale;
            double right = AppWindow.TitleBar.RightInset / scale;
            AppTitleBar.Padding = new(8 + left, 0, 8 + right, 0);

            bool canvas = currentPage == MainPage.Canvas;
            double usableWidth = Math.Max(0, AppTitleBar.ActualWidth - AppTitleBar.Padding.Left - AppTitleBar.Padding.Right);
            double dragWidth = AppTitleBar.ColumnDefinitions[3].Width.Value;
            double toolbarMargins = CanvasToolbarHost.Margin.Left + CanvasToolbarHost.Margin.Right;
            // Even narrow windows retain the active-tool picker, menus and a drag area.
            AppMenuHost.MaxWidth = Math.Max(0, usableWidth - TitleBarNavigation.ActualWidth - dragWidth -
                (canvas ? TitleBarToolbarMinimumWidth() + toolbarMargins + 8 : 0));
            AppTitleBar.UpdateLayout();
            UpdateCanvasToolbarLayout();
            AppTitleBar.UpdateLayout();

            Rect titleBounds = AppTitleBar.TransformToVisual(RootGrid).TransformBounds(
                new Rect(AppTitleBar.Padding.Left, 0, usableWidth, AppTitleBar.ActualHeight));
            List<RectInt32> regions = [];
            AddTitleBarPassthrough(regions, TitleBarBackButton, scale, titleBounds);
            AddTitleBarPassthrough(regions, AppMenuHost, scale, titleBounds);
            if (canvas)
            {
                AddTitleBarPassthrough(regions, ToolLockButton, scale, titleBounds, CanvasToolbarHost);
                foreach (var button in GetCanvasToolButtons()) AddTitleBarPassthrough(regions, button, scale, titleBounds, CanvasToolbarHost);
                AddTitleBarPassthrough(regions, DenseToolPickerButton, scale, titleBounds, CanvasToolbarHost);
                AddTitleBarPassthrough(regions, ToolbarOverflowButton, scale, titleBounds, CanvasToolbarHost);
                AddTitleBarPassthrough(regions, MoreToolsButton, scale, titleBounds, CanvasToolbarHost);
            }
            titleBarInput ??= InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
            int x = (int)Math.Floor(titleBounds.Left * scale), y = (int)Math.Floor(titleBounds.Top * scale);
            TitleBarInputRegions.Apply(titleBarInput, new(x, y, (int)Math.Ceiling(titleBounds.Right * scale) - x,
                (int)Math.Ceiling(titleBounds.Bottom * scale) - y), regions);
        });
    }

    private double TitleBarToolbarMinimumWidth() =>
        ToolLockButton.Width + HorizontalChrome(ToolLockSurface) + HorizontalChrome(CanvasToolGroupSurface) +
        DenseToolPickerButton.Width +
        MoreToolsButton.Width + HorizontalChrome(MoreToolsSurface) + CanvasToolbar.Spacing * 2;

    private void AddTitleBarPassthrough(List<RectInt32> regions, FrameworkElement element, double scale,
        Rect titleBounds, FrameworkElement? clipOwner = null)
    {
        if (element.ActualWidth <= 0 || element.ActualHeight <= 0) return;
        // Collapsed overflow/tool surfaces may retain their children's previous ActualWidth.
        // They must not leave invisible client holes in the caption when the toolbar changes tier.
        for (DependencyObject? ancestor = element; ancestor is not null; ancestor = VisualTreeHelper.GetParent(ancestor))
            if (ancestor is FrameworkElement { Visibility: Visibility.Collapsed }) return;
        Rect bounds = element.TransformToVisual(RootGrid).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
        double left = Math.Max(bounds.Left, titleBounds.Left), top = Math.Max(bounds.Top, titleBounds.Top);
        double right = Math.Min(bounds.Right, titleBounds.Right), bottom = Math.Min(bounds.Bottom, titleBounds.Bottom);
        if (clipOwner is not null)
        {
            Rect clip = clipOwner.TransformToVisual(RootGrid).TransformBounds(new Rect(0, 0, clipOwner.ActualWidth, clipOwner.ActualHeight));
            left = Math.Max(left, clip.Left); top = Math.Max(top, clip.Top);
            right = Math.Min(right, clip.Right); bottom = Math.Min(bottom, clip.Bottom);
        }
        if (right <= left || bottom <= top) return;
        int x = (int)Math.Floor(left * scale), y = (int)Math.Floor(top * scale);
        regions.Add(new(x, y, (int)Math.Ceiling(right * scale) - x, (int)Math.Ceiling(bottom * scale) - y));
    }

    private void UpdateWindowHeader()
    {
        bool canvas = currentPage == MainPage.Canvas;
        AppTitleText.Text = currentPage switch
        {
            MainPage.Collaboration => AppText.Get("Collaboration"),
            MainPage.Settings => AppText.Get("Settings"),
            MainPage.Trash => AppText.Get("RecentlyDeleted"),
            _ => string.Empty,
        };
        AppTitleText.Visibility = AppTitleText.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        Title = canvas ? ViewModel.WindowTitle : "ExcalidrawZ";
        QueueTitleBarRegions();
    }

    private void DisposeTitleBarInput()
    {
        if (titleBarXamlRoot is not null) titleBarXamlRoot.Changed -= TitleBarRoot_Changed;
        titleBarXamlRoot = null;
        titleBarInput = null;
    }
}
