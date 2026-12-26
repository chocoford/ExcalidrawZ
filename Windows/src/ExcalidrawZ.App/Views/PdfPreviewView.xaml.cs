using System.Globalization;
using ExcalidrawZ.Canvas.Input;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Data.Pdf;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using VirtualKey = Windows.System.VirtualKey;
using VirtualKeyModifiers = Windows.System.VirtualKeyModifiers;

namespace ExcalidrawZ.App.Views;

public sealed partial class PdfPreviewView : UserControl, IAsyncDisposable
{
    private readonly DispatcherQueueTimer renderTimer;
    private readonly SemaphoreSlim renderGate = new(1, 1);
    private readonly List<Task> renderTasks = [];
    private InMemoryRandomAccessStream? source;
    private PdfDocument? document;
    private CancellationTokenSource? renderCancellation;
    private CancellationToken sourceToken;
    private PdfPreviewFit fit = PdfPreviewFit.Page;
    private double zoom = 1;
    private double pageWidth;
    private double pageHeight;
    private uint pageIndex;
    private long generation;
    private bool initialized;
    private bool changingZoomBox;
    private bool closed;
    private XamlRoot? observedRoot;
    private double displayScale = 1;

    public PdfPreviewView()
    {
        InitializeComponent();
        renderTimer = DispatcherQueue.CreateTimer();
        renderTimer.Interval = TimeSpan.FromMilliseconds(180);
        renderTimer.IsRepeating = false;
        renderTimer.Tick += RenderTimer_Tick;
        initialized = true;
    }

    public event EventHandler? OpenRequested;
    public event EventHandler? RetryRequested;

    public void Prepare(string message)
    {
        generation++;
        renderTimer.Stop();
        renderCancellation?.Cancel();
        document = null;
        PageImage.Source = null;
        DocumentScroll.Visibility = Visibility.Collapsed;
        Placeholder.Visibility = Visibility.Visible;
        LoadingRing.IsActive = true;
        StatusLabel.Text = message;
        RetryButton.Visibility = Visibility.Collapsed;
        OpenButton.IsEnabled = false;
        ZoomBox.IsEnabled = ZoomInButton.IsEnabled = ZoomOutButton.IsEnabled = false;
        PreviousButton.Visibility = NextButton.Visibility = Visibility.Collapsed;
        PageLabel.Text = "1 / 1";
        ClearMessage();
    }

    public void SetExportReady(bool ready) => OpenButton.IsEnabled = ready;

    public async Task LoadAsync(byte[] bytes, CancellationToken token)
    {
        await CancelRendersAsync();
        source?.Dispose();
        source = new InMemoryRandomAccessStream();
        using (DataWriter writer = new(source.GetOutputStreamAt(0)))
        {
            writer.WriteBytes(bytes);
            await writer.StoreAsync().AsTask(token);
            writer.DetachStream();
        }
        source.Seek(0);
        StatusLabel.Text = AppText.Get("PreparingPreview");
        document = await PdfDocument.LoadFromStreamAsync(source).AsTask(token);
        token.ThrowIfCancellationRequested();
        sourceToken = token;
        pageIndex = 0;
        fit = PdfPreviewFit.Page;
        SelectPage();
        ApplyFit();
        await QueueRender();
        token.ThrowIfCancellationRequested();
    }

    public void ShowError(string message)
        => ShowUnavailable(message, InfoBarSeverity.Error);

    public void ShowUnavailable(string message, InfoBarSeverity severity = InfoBarSeverity.Warning)
    {
        LoadingRing.IsActive = false;
        StatusLabel.Text = AppText.Get("PreviewUnavailable_b99fa6c");
        Placeholder.Visibility = PageImage.Source is null ? Visibility.Visible : Visibility.Collapsed;
        RetryButton.Visibility = Visibility.Visible;
        ShowMessage(message, severity);
    }

    public void ShowMessage(string message, InfoBarSeverity severity)
    {
        Notice.Message = message;
        Notice.Severity = severity;
        Notice.Visibility = Visibility.Visible;
        Notice.IsOpen = true;
    }

    public void ClearMessage()
    {
        Notice.IsOpen = false;
        Notice.Visibility = Visibility.Collapsed;
    }

    public async ValueTask DisposeAsync()
    {
        if (closed) return;
        closed = true;
        generation++;
        StopObservingRoot();
        renderTimer.Stop();
        renderTimer.Tick -= RenderTimer_Tick;
        await CancelRendersAsync();
        PageImage.Source = null;
        document = null;
        source?.Dispose();
        source = null;
        renderGate.Dispose();
        GC.SuppressFinalize(this);
    }

    private async Task CancelRendersAsync()
    {
        renderTimer.Stop();
        renderCancellation?.Cancel();
        await Task.WhenAll(renderTasks);
        renderTasks.Clear();
    }

    private void SelectPage()
    {
        if (document is null) return;
        using PdfPage page = document.GetPage(pageIndex);
        pageWidth = page.Size.Width;
        pageHeight = page.Size.Height;
        PageImage.Source = null;
        Placeholder.Visibility = Visibility.Visible;
        LoadingRing.IsActive = true;
        PageLabel.Text = $"{pageIndex + 1} / {document.PageCount}";
        PreviousButton.Visibility = NextButton.Visibility = document.PageCount > 1 ? Visibility.Visible : Visibility.Collapsed;
        PreviousButton.IsEnabled = pageIndex > 0;
        NextButton.IsEnabled = pageIndex + 1 < document.PageCount;
        ZoomBox.IsEnabled = true;
        DocumentScroll.Visibility = Visibility.Visible;
        DocumentScroll.UpdateLayout();
    }

    private void ApplyFit()
    {
        if (document is null || fit == PdfPreviewFit.Custom) return;
        double width = Math.Max(1, DocumentScroll.ViewportWidth);
        double height = Math.Max(1, DocumentScroll.ViewportHeight);
        SetZoom(PdfPreviewLayout.Fit(pageWidth, pageHeight, width, height, fit), fit);
    }

    private void SetZoom(double value, PdfPreviewFit mode)
    {
        if (closed || document is null) return;
        value = Math.Clamp(value, PdfPreviewLayout.MinimumZoom, PdfPreviewLayout.MaximumZoom);
        double x = PdfPreviewLayout.CenteredOffset(pageWidth, DocumentScroll.ViewportWidth, DocumentScroll.HorizontalOffset, zoom, value);
        double y = PdfPreviewLayout.CenteredOffset(pageHeight, DocumentScroll.ViewportHeight, DocumentScroll.VerticalOffset, zoom, value);
        zoom = value;
        fit = mode;
        Paper.Width = pageWidth * zoom;
        Paper.Height = pageHeight * zoom;
        changingZoomBox = true;
        ZoomBox.SelectedIndex = mode switch { PdfPreviewFit.Page => 0, PdfPreviewFit.Width => 1, _ => -1 };
        ZoomBox.PlaceholderText = $"{zoom * 100:0}%";
        changingZoomBox = false;
        ZoomInButton.IsEnabled = zoom < PdfPreviewLayout.MaximumZoom;
        ZoomOutButton.IsEnabled = zoom > PdfPreviewLayout.MinimumZoom;
        DocumentScroll.UpdateLayout();
        DocumentScroll.ChangeView(mode == PdfPreviewFit.Custom ? x : 0, mode == PdfPreviewFit.Custom ? y : 0, null, true);
        renderTimer.Stop();
        renderTimer.Start();
    }

    private Task QueueRender()
    {
        renderTimer.Stop();
        renderCancellation?.Cancel();
        if (closed || document is null || sourceToken.IsCancellationRequested) return Task.CompletedTask;
        renderCancellation = CancellationTokenSource.CreateLinkedTokenSource(sourceToken);
        renderTasks.RemoveAll(task => task.IsCompleted);
        Task task = RenderAsync(document, pageIndex, generation, zoom, renderCancellation);
        renderTasks.Add(task);
        return task;
    }

    private async Task RenderAsync(PdfDocument pdf, uint index, long version, double scale, CancellationTokenSource cancellation)
    {
        CancellationToken token = cancellation.Token;
        bool entered = false;
        try
        {
            RenderIndicator.IsActive = true;
            await renderGate.WaitAsync(token);
            entered = true;
            using PdfPage page = pdf.GetPage(index);
            var size = PdfPreviewLayout.RasterSize(page.Size.Width, page.Size.Height, scale, XamlRoot?.RasterizationScale ?? 1);
            using InMemoryRandomAccessStream image = new();
            await page.RenderToStreamAsync(image, new PdfPageRenderOptions
            {
                DestinationWidth = size.Width, DestinationHeight = size.Height,
                BitmapEncoderId = BitmapEncoder.PngEncoderId, BackgroundColor = Microsoft.UI.Colors.White,
            }).AsTask(token);
            image.Seek(0);
            BitmapImage bitmap = new();
            await bitmap.SetSourceAsync(image).AsTask(token);
            token.ThrowIfCancellationRequested();
            if (closed || generation != version) return;
            PageImage.Source = bitmap;
            Placeholder.Visibility = Visibility.Collapsed;
            LoadingRing.IsActive = false;
            RetryButton.Visibility = Visibility.Collapsed;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception exception)
        {
            if (!closed && generation == version && !token.IsCancellationRequested)
            {
                ShowUnavailable(AppText.Format("ThePDFIsReadyTo_64c191f", exception.Message));
            }
        }
        finally
        {
            if (entered) renderGate.Release();
            if (ReferenceEquals(renderCancellation, cancellation)) { renderCancellation = null; RenderIndicator.IsActive = false; }
            cancellation.Dispose();
        }
    }

    private void RenderTimer_Tick(DispatcherQueueTimer sender, object args) => _ = QueueRender();
    private void Preview_Loaded(object sender, RoutedEventArgs args)
    {
        StopObservingRoot();
        observedRoot = XamlRoot;
        if (observedRoot is null) return;
        displayScale = observedRoot.RasterizationScale;
        observedRoot.Changed += Root_Changed;
    }
    private void Preview_Unloaded(object sender, RoutedEventArgs args) => StopObservingRoot();
    private void StopObservingRoot()
    {
        if (observedRoot is not null) observedRoot.Changed -= Root_Changed;
        observedRoot = null;
    }
    private void Root_Changed(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        if (Math.Abs(displayScale - sender.RasterizationScale) < 0.001) return;
        displayScale = sender.RasterizationScale;
        if (!closed && document is not null) { renderTimer.Stop(); renderTimer.Start(); }
    }
    private void Viewport_SizeChanged(object sender, SizeChangedEventArgs args) { if (initialized) ApplyFit(); }
    private void Preview_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (!initialized) return;
        bool compact = args.NewSize.Width < 420;
        Grid.SetRow(ZoomTools, compact ? 1 : 0);
        Grid.SetColumn(ZoomTools, compact ? 0 : 1);
        Grid.SetColumnSpan(ZoomTools, compact ? 3 : 1);
        Toolbar.RowSpacing = compact ? 6 : 0;
    }
    private void Zoom_Changed(object sender, SelectionChangedEventArgs args)
    {
        if (!initialized || changingZoomBox || document is null) return;
        if (ZoomBox.SelectedIndex is 0 or 1) { fit = ZoomBox.SelectedIndex == 0 ? PdfPreviewFit.Page : PdfPreviewFit.Width; ApplyFit(); }
        else if (ZoomBox.SelectedItem is ComboBoxItem { Tag: string value } && double.TryParse(value, CultureInfo.InvariantCulture, out double selected)) SetZoom(selected, PdfPreviewFit.Custom);
    }
    private void ZoomIn_Click(object sender, RoutedEventArgs args) => SetZoom(zoom * 1.25, PdfPreviewFit.Custom);
    private void ZoomOut_Click(object sender, RoutedEventArgs args) => SetZoom(zoom / 1.25, PdfPreviewFit.Custom);
    private void Open_Click(object sender, RoutedEventArgs args) => OpenRequested?.Invoke(this, EventArgs.Empty);
    private void Retry_Click(object sender, RoutedEventArgs args) => RetryRequested?.Invoke(this, EventArgs.Empty);
    private void Notice_Closed(InfoBar sender, InfoBarClosedEventArgs args) => Notice.Visibility = Visibility.Collapsed;
    private void Previous_Click(object sender, RoutedEventArgs args) => ChangePage(-1);
    private void Next_Click(object sender, RoutedEventArgs args) => ChangePage(1);
    private void ChangePage(int direction)
    {
        long next = (long)pageIndex + direction;
        if (document is null || next < 0 || next >= document.PageCount) return;
        pageIndex = (uint)next;
        SelectPage();
        if (fit == PdfPreviewFit.Custom) SetZoom(zoom, PdfPreviewFit.Custom);
        else ApplyFit();
        _ = QueueRender();
    }
    private void Preview_PointerWheelChanged(object sender, PointerRoutedEventArgs args)
    {
        if (!args.KeyModifiers.HasFlag(VirtualKeyModifiers.Control) || document is null) return;
        var pointer = args.GetCurrentPoint(DocumentScroll).Properties;
        if (pointer.IsHorizontalMouseWheel || pointer.MouseWheelDelta == 0) return;
        args.Handled = true;
        SetZoom(zoom * (pointer.MouseWheelDelta > 0 ? 1.15 : 1 / 1.15), PdfPreviewFit.Custom);
    }
    private void Preview_KeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (document is null || !Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down)) return;
        if (args.Key is VirtualKey.Add or (VirtualKey)187) SetZoom(zoom * 1.25, PdfPreviewFit.Custom);
        else if (args.Key is VirtualKey.Subtract or (VirtualKey)189) SetZoom(zoom / 1.25, PdfPreviewFit.Custom);
        else if (args.Key == VirtualKey.Number0) { fit = PdfPreviewFit.Page; ApplyFit(); }
        else return;
        args.Handled = true;
    }
}
