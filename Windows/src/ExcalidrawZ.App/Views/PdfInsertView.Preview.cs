using ExcalidrawZ.Canvas.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Data.Pdf;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace ExcalidrawZ.App.Views;

public sealed partial class PdfInsertView
{
    private sealed class PageCard(Grid root, Border paper, Image image, ProgressRing ring, TextBlock error)
    {
        public Grid Root { get; } = root;
        public Border Paper { get; } = paper;
        public Image Image { get; } = image;
        public ProgressRing Ring { get; } = ring;
        public TextBlock Error { get; } = error;
        public CancellationTokenSource? Cancellation { get; set; }
        public double RenderedWidth { get; set; }
        public bool Failed { get; set; }
    }

    private readonly Dictionary<int, PageCard> cards = [];
    private readonly List<Task> thumbnailTasks = [];
    private readonly SemaphoreSlim renderGate = new(1, 1);
    private PdfInsertPreviewLayout? galleryLayout;

    private void RebuildGallery()
    {
        if (closed || loading || document is null || pageSizes.Count == 0) return;
        int wrap = double.IsFinite(WrapBox.Value) ? (int)Math.Clamp(WrapBox.Value, 1, 10) : 1;
        galleryLayout = PdfInsertLayout.Arrange(pageSizes, Mode, Direction, wrap, GalleryScroll.ViewportWidth, GalleryScroll.ViewportHeight);
        PageCanvas.Width = galleryLayout.Width;
        PageCanvas.Height = galleryLayout.Height;
        UpdateVisiblePages();
    }

    private void UpdateVisiblePages()
    {
        if (closed || loading || IsInserting || document is null || galleryLayout is null) return;
        double left = Math.Max(0, GalleryScroll.HorizontalOffset - 240);
        double top = Math.Max(0, GalleryScroll.VerticalOffset - 400);
        double right = GalleryScroll.HorizontalOffset + Math.Max(1, GalleryScroll.ViewportWidth) + 240;
        double bottom = GalleryScroll.VerticalOffset + Math.Max(1, GalleryScroll.ViewportHeight) + 400;
        HashSet<int> visible = [];
        for (int index = 0; index < galleryLayout.Pages.Count; index++)
        {
            var bounds = galleryLayout.Pages[index];
            if (bounds.X > right || bounds.Y > bottom || bounds.X + bounds.Width < left || bounds.Y + bounds.Height + 20 < top) continue;
            visible.Add(index);
            if (!cards.TryGetValue(index, out PageCard? card))
            {
                card = CreateCard(index);
                cards.Add(index, card);
                PageCanvas.Children.Add(card.Root);
            }
            Microsoft.UI.Xaml.Controls.Canvas.SetLeft(card.Root, bounds.X);
            Microsoft.UI.Xaml.Controls.Canvas.SetTop(card.Root, bounds.Y);
            card.Root.Width = bounds.Width;
            card.Root.Height = bounds.Height + 20;
            card.Paper.Height = bounds.Height;
            double desiredWidth = bounds.Width * (XamlRoot?.RasterizationScale ?? 1);
            if (!card.Failed && card.Cancellation is null && (card.Image.Source is null || card.RenderedWidth < desiredWidth * 0.8))
            {
                card.Cancellation = CancellationTokenSource.CreateLinkedTokenSource(documentCancellation.Token);
                thumbnailTasks.RemoveAll(task => task.IsCompleted);
                thumbnailTasks.Add(RenderThumbnailAsync(index, card, bounds.Width, card.Cancellation));
            }
        }
        foreach (int index in cards.Keys.Where(index => !visible.Contains(index)).ToArray()) RemoveCard(index);
    }

    private static PageCard CreateCard(int index)
    {
        Image image = new() { Stretch = Stretch.Uniform };
        ProgressRing ring = new() { Width = 16, Height = 16, IsActive = true, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        TextBlock error = new() { Text = AppText.Get("PreviewUnavailable_b99fa6c"), FontSize = 11, TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed, Foreground = new SolidColorBrush(Microsoft.UI.Colors.DimGray) };
        Grid page = new();
        page.Children.Add(image);
        page.Children.Add(ring);
        page.Children.Add(error);
        Border paper = new() { Child = page, Background = new SolidColorBrush(Microsoft.UI.Colors.White), BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(48, 0, 0, 0)), BorderThickness = new Thickness(1) };
        Grid root = new() { RowSpacing = 4 };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(16) });
        root.Children.Add(paper);
        TextBlock number = new() { Text = AppText.Format("Page_502a795", index + 1), FontSize = 11, TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis };
        Grid.SetRow(number, 1);
        root.Children.Add(number);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(root, AppText.Format("PDFPage_e4eb8f3", index + 1));
        return new(root, paper, image, ring, error);
    }

    private async Task RenderThumbnailAsync(int index, PageCard card, double width, CancellationTokenSource cancellation)
    {
        CancellationToken token = cancellation.Token;
        double density = XamlRoot?.RasterizationScale ?? 1;
        card.Ring.IsActive = true;
        card.Ring.Visibility = Visibility.Visible;
        card.Error.Visibility = Visibility.Collapsed;
        try
        {
            byte[] png = await RenderPageAsync(index, width, density, token);
            using MemoryStream stream = new(png, writable: false);
            using var random = stream.AsRandomAccessStream();
            BitmapImage image = new();
            await image.SetSourceAsync(random).AsTask(token);
            token.ThrowIfCancellationRequested();
            if (closed || !cards.TryGetValue(index, out var current) || !ReferenceEquals(current, card)) return;
            card.Image.Source = image;
            card.RenderedWidth = width * density;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception)
        {
            if (!closed && !token.IsCancellationRequested) { card.Failed = true; card.Error.Visibility = Visibility.Visible; }
        }
        finally
        {
            card.Ring.IsActive = false;
            card.Ring.Visibility = Visibility.Collapsed;
            if (ReferenceEquals(card.Cancellation, cancellation)) card.Cancellation = null;
            cancellation.Dispose();
        }
    }

    private async Task<byte[]> RenderPageAsync(int index, double width, double density, CancellationToken token)
    {
        await renderGate.WaitAsync(token);
        try
        {
            token.ThrowIfCancellationRequested();
            using PdfPage page = document!.GetPage((uint)index);
            var size = PdfPreviewLayout.RasterSize(page.Size.Width, page.Size.Height, width / page.Size.Width, density);
            using InMemoryRandomAccessStream stream = new();
            await page.RenderToStreamAsync(stream, new PdfPageRenderOptions { DestinationWidth = size.Width, DestinationHeight = size.Height,
                BitmapEncoderId = BitmapEncoder.PngEncoderId, BackgroundColor = Microsoft.UI.Colors.White }).AsTask(token);
            token.ThrowIfCancellationRequested();
            stream.Seek(0);
            using Stream input = stream.AsStreamForRead();
            using MemoryStream bytes = new();
            await input.CopyToAsync(bytes, token);
            return bytes.ToArray();
        }
        finally { renderGate.Release(); }
    }

    private void RemoveCard(int index)
    {
        if (!cards.Remove(index, out var card)) return;
        card.Cancellation?.Cancel();
        card.Image.Source = null;
        PageCanvas.Children.Remove(card.Root);
    }

    private void ClearCards()
    {
        foreach (int index in cards.Keys.ToArray()) RemoveCard(index);
        galleryLayout = null;
        PageCanvas.Width = PageCanvas.Height = 0;
    }

    private void Gallery_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs args) => UpdateVisiblePages();
    private void Gallery_SizeChanged(object sender, SizeChangedEventArgs args) { if (initialized) RebuildGallery(); }
}
