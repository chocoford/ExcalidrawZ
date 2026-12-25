using System.Diagnostics;
using ExcalidrawZ.App.ViewModels;
using ExcalidrawZ.App.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using CanvasPanel = Microsoft.UI.Xaml.Controls.Canvas;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private static readonly TimeSpan FileReturnDuration = TimeSpan.FromMilliseconds(300);

    private sealed record FileReturnTransition(
        ListViewBase List, object Item, Rect Viewport, ImageSource? Preview, bool Locked);

    private (FrameworkElement Cover, Rect Viewport, Rect Destination)? activeFileReturn;
    private readonly Stopwatch fileReturnClock = new();

    private async Task ShowFileReturnPageAsync(MainPage page, PageTransitionDirection direction = PageTransitionDirection.Automatic)
    {
        if (isDisposed) return;
        if (currentPage != MainPage.Canvas)
        {
            ShowPage(page, direction);
            return;
        }

        CollaborationRoomItem? room = currentCollaborationRoom;
        string? path = PresentedDrawingPath;
        var (list, item, document) = FindFilePageCard(page, path, room);
        long navigation = linkedFolderNavigationGeneration;
        long openIntent = documentOpenIntentGeneration;
        long access = unlockGeneration;
        bool locked = securityLockedDocumentPath is not null || document?.CoverAccess == FileCoverAccess.Locked;
        if (trailingSidebarTransition is { To: 0 }) CompleteTrailingSidebarAnimation();
        CanvasWorkspace.UpdateLayout();
        ImageSource? viewportCover = locked ? null : await CacheCurrentFileViewportAsync();
        if (isDisposed || currentPage != MainPage.Canvas || navigation != linkedFolderNavigationGeneration ||
            openIntent != documentOpenIntentGeneration || room != currentCollaborationRoom ||
            !string.Equals(path, PresentedDrawingPath, StringComparison.OrdinalIgnoreCase)) return;

        FileReturnTransition? transition = null;
        if (list is not null && item is not null && list.Items.Contains(item) && AreSystemAnimationsEnabled() &&
            (locked || ViewModel.IsCanvasReady && activeFileOpenTransition is null))
        {
            Rect viewport = FileTransitionBounds(CanvasWorkspace);
            ImageSource? preview = locked ? null : viewportCover ?? document?.CoverImage;
            if (viewport.Width > 0 && viewport.Height > 0 && (locked || preview is not null && access == unlockGeneration))
                transition = new(list, item, viewport, preview, locked);
        }
        ShowPage(page, PageTransitionDirection.None, transition);
    }

    private void StartFileReturnTransition(FileReturnTransition transition)
    {
        if (RevealFileCardCover(transition.List, transition.Item) is not { } cover) return;
        Rect destination = FileTransitionBounds(cover);
        activeFileReturn = (cover, transition.Viewport, destination);
        FileReturnPreview.Source = transition.Preview;
        FileReturnLockIcon.Visibility = transition.Locked ? Visibility.Visible : Visibility.Collapsed;
        cover.Opacity = 0;
        FileReturnLayer.Visibility = Visibility.Visible;
        ApplyFileReturnFrame(transition.Viewport, destination, 0);
        fileReturnClock.Restart();
        CompositionTarget.Rendering += FileReturn_Rendering;
    }

    private FrameworkElement? RevealFileCardCover(ListViewBase list, object item)
    {
        PagesHost.UpdateLayout();
        if (list.ContainerFromItem(item) is null)
        {
            list.ScrollIntoView(item);
            PagesHost.UpdateLayout();
        }
        if (FindFileCardCover(list.ContainerFromItem(item)) is not { } cover) return null;

        if (!IsFileCardVisible(cover, list))
        {
            cover.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
            PagesHost.UpdateLayout();
            if (!IsFileCardVisible(cover, list)) return null;
        }
        return cover;
    }

    private Rect FileTransitionBounds(FrameworkElement element) => element.TransformToVisual(PagesHost)
        .TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));

    private bool IsFileCardVisible(Rect bounds) => bounds.Width > 0 && bounds.Height > 0 &&
        bounds.Left >= -1 && bounds.Top >= -1 &&
        bounds.Right <= PagesHost.ActualWidth + 1 && bounds.Bottom <= PagesHost.ActualHeight + 1;

    private bool IsFileCardVisible(FrameworkElement cover, ListViewBase list)
    {
        Rect bounds = FileTransitionBounds(cover);
        Rect viewport = FileTransitionBounds(list);
        return IsFileCardVisible(bounds) && bounds.Left >= viewport.Left - 1 && bounds.Top >= viewport.Top - 1 &&
            bounds.Right <= viewport.Right + 1 && bounds.Bottom <= viewport.Bottom + 1;
    }

    private static FrameworkElement? FindFileCardCover(DependencyObject? container)
    {
        if (container is FileHomeItemView card) return card.TransitionSource;
        if (container is null) return null;
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(container); index++)
        {
            if (FindFileCardCover(VisualTreeHelper.GetChild(container, index)) is { } cover) return cover;
        }
        return null;
    }

    private void FileReturn_Rendering(object? sender, object args)
    {
        if (activeFileReturn is not { } transition) return;
        double progress = fileReturnClock.Elapsed.TotalMilliseconds / FileReturnDuration.TotalMilliseconds;
        if (progress >= 1 || !transition.Cover.IsLoaded || FileTransitionBounds(transition.Cover) != transition.Destination)
        {
            StopFileReturnTransition();
            return;
        }
        ApplyFileReturnFrame(transition.Viewport, transition.Destination, progress * progress * (3 - 2 * progress));
    }

    private void ApplyFileReturnFrame(Rect viewport, Rect destination, double progress)
    {
        double Interpolate(double from, double to) => from + (to - from) * progress;
        CanvasPanel.SetLeft(FileReturnSurface, Interpolate(viewport.X, destination.X));
        CanvasPanel.SetTop(FileReturnSurface, Interpolate(viewport.Y, destination.Y));
        FileReturnSurface.Width = Interpolate(viewport.Width, destination.Width);
        FileReturnSurface.Height = Interpolate(viewport.Height, destination.Height);
        FileReturnSurface.CornerRadius = new CornerRadius(7 * progress);
        if (FileReturnLockIcon.Visibility == Visibility.Visible)
            FileReturnLockIcon.FontSize = Interpolate(72, 34);
    }

    private void StopFileReturnTransition()
    {
        if (activeFileReturn is not { } transition) return;
        CompositionTarget.Rendering -= FileReturn_Rendering;
        fileReturnClock.Stop();
        transition.Cover.Opacity = 1;
        FileReturnLayer.Visibility = Visibility.Collapsed;
        FileReturnPreview.Source = null;
        activeFileReturn = null;
    }
}
