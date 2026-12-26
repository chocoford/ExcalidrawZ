using System.Text.Json.Nodes;
using ExcalidrawZ.Canvas.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.Data.Pdf;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;

namespace ExcalidrawZ.App.Views;

public sealed record PdfInsertSource(string Name, byte[] Bytes, double? SceneX = null, double? SceneY = null);

public sealed partial class PdfInsertView : UserControl, IAsyncDisposable
{
    private readonly nint windowHandle;
    private readonly Func<JsonObject, CancellationToken, Task> insert;
    private readonly CancellationTokenSource lifetime = new();
    private readonly List<Task> operations = [];
    private readonly List<PdfInsertPageSize> pageSizes = [];
    private CancellationTokenSource documentCancellation;
    private PdfDocument? document;
    private InMemoryRandomAccessStream? sourceStream;
    private byte[]? pdfBytes;
    private double? sceneX;
    private double? sceneY;
    private bool initialized;
    private bool choosing;
    private bool loading;
    private bool closed;
    private bool canRetry = true;

    public PdfInsertView(nint windowHandle, Func<JsonObject, CancellationToken, Task> insert)
    {
        this.windowHandle = windowHandle;
        this.insert = insert;
        documentCancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        InitializeComponent();
        initialized = true;
        UpdateButtons();
    }

    public event EventHandler? CloseRequested;
    public bool IsInserting { get; private set; }
    private bool Busy => choosing || loading || IsInserting;
    private PdfInsertMode Mode => TilesMode.IsChecked == true ? PdfInsertMode.Tiles : PdfInsertMode.Viewer;
    private PdfInsertDirection Direction => DirectionBox.SelectedIndex == 1 ? PdfInsertDirection.Horizontal : PdfInsertDirection.Vertical;
    public void RefreshPreview() => RebuildGallery();

    public void LoadSource(PdfInsertSource source)
    {
        if (Busy || closed) return;
        sceneX = source.SceneX;
        sceneY = source.SceneY;
        operations.Add(LoadDocumentAsync(source.Name, _ => Task.FromResult(source.Bytes)));
    }

    public void Cancel()
    {
        if (!lifetime.IsCancellationRequested) lifetime.Cancel();
    }

    public async ValueTask DisposeAsync()
    {
        if (closed) return;
        closed = true;
        Cancel();
        await Task.WhenAll(operations);
        await ClearDocumentAsync();
        documentCancellation.Dispose();
        renderGate.Dispose();
        lifetime.Dispose();
        GC.SuppressFinalize(this);
    }

    private void Choose_Click(object sender, RoutedEventArgs args)
    {
        if (!Busy && !closed) operations.Add(ChooseAsync());
    }

    private async Task ChooseAsync()
    {
        choosing = true;
        UpdateButtons();
        try
        {
            FileOpenPicker picker = new() { SuggestedStartLocation = PickerLocationId.DocumentsLibrary, ViewMode = PickerViewMode.List };
            picker.FileTypeFilter.Add(".pdf");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, windowHandle);
            StorageFile? file = await picker.PickSingleFileAsync().AsTask(lifetime.Token);
            if (file is not null && !closed) await LoadFileAsync(file);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception exception) { if (!closed) ShowMessage(exception.Message, InfoBarSeverity.Error); }
        finally { choosing = false; if (!closed) UpdateButtons(); }
    }

    private Task LoadFileAsync(StorageFile file) => LoadDocumentAsync(file.Name, async token =>
    {
        using var stream = await file.OpenReadAsync().AsTask(token);
        if (stream.Size > PdfInsertLayout.MaximumInputBytes) throw new InvalidDataException("Choose a PDF no larger than 20 MB.");
        using Stream input = stream.AsStreamForRead();
        using MemoryStream bytes = new();
        await input.CopyToAsync(bytes, token);
        return bytes.ToArray();
    });

    private async Task LoadDocumentAsync(string name, Func<CancellationToken, Task<byte[]>> read)
    {
        loading = true;
        UpdateButtons();
        ClearMessage();
        ProgressLabel.Text = AppText.Get("LoadingPDF_4235e95");
        LoadingRing.IsActive = true;
        LoadingRing.Visibility = Visibility.Visible;
        PlaceholderIcon.Visibility = Visibility.Collapsed;
        PlaceholderLabel.Text = AppText.Get("LoadingPDF_4235e95");
        Placeholder.Visibility = Visibility.Visible;
        try
        {
            await ClearDocumentAsync();
            CancellationToken token = documentCancellation.Token;
            byte[] bytes = await read(token);
            if (bytes.Length == 0 || bytes.Length > PdfInsertLayout.MaximumInputBytes)
                throw new InvalidDataException("Choose a nonempty PDF no larger than 20 MB.");
            sourceStream = new InMemoryRandomAccessStream();
            using (DataWriter writer = new(sourceStream.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(bytes);
                await writer.StoreAsync().AsTask(token);
                writer.DetachStream();
            }
            sourceStream.Seek(0);
            PdfDocument candidate = await PdfDocument.LoadFromStreamAsync(sourceStream).AsTask(token);
            if (candidate.PageCount is 0 or > PdfInsertLayout.MaximumViewerPages)
                throw new InvalidDataException("Choose a PDF containing 1 to 10,000 pages.");
            List<PdfInsertPageSize> sizes = new((int)candidate.PageCount);
            for (uint index = 0; index < candidate.PageCount; index++)
            {
                token.ThrowIfCancellationRequested();
                using PdfPage page = candidate.GetPage(index);
                if (!double.IsFinite(page.Size.Width) || !double.IsFinite(page.Size.Height) || page.Size.Width <= 0 || page.Size.Height <= 0)
                    throw new InvalidDataException($"Page {index + 1} has invalid dimensions.");
                sizes.Add(new(page.Size.Width, page.Size.Height));
                if (index % 64 == 0) await Task.Yield();
            }
            token.ThrowIfCancellationRequested();
            document = candidate;
            pdfBytes = bytes;
            pageSizes.AddRange(sizes);
            FileNameLabel.Text = name;
            ToolTipService.SetToolTip(FileNameLabel, name);
            string count = sizes.Count == 1 ? "1 page" : $"{sizes.Count} pages";
            string size = bytes.Length < 1024 * 1024 ? $"{Math.Ceiling(bytes.Length / 1024d):0} KB" : $"{bytes.Length / (1024d * 1024):0.#} MB";
            FileDetailsLabel.Text = $"{count} · {size}";
            PageCountLabel.Text = count;
            FileCard.Visibility = Visibility.Visible;
            ChooseButton.Visibility = Visibility.Collapsed;
            Placeholder.Visibility = Visibility.Collapsed;
            GalleryScroll.Visibility = Visibility.Visible;
            GalleryScroll.ChangeView(0, 0, null, true);
            ProgressLabel.Text = string.Empty;
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception exception)
        {
            if (!closed)
            {
                PlaceholderLabel.Text = AppText.Get("SelectAnotherPDFFileTo_80e1fa8");
                ProgressLabel.Text = string.Empty;
                ShowMessage(AppText.Get("CouldNotLoadThePDF_708d197") + exception.Message, InfoBarSeverity.Error);
            }
            sourceStream?.Dispose();
            sourceStream = null;
        }
        finally
        {
            loading = false;
            LoadingRing.IsActive = false;
            LoadingRing.Visibility = Visibility.Collapsed;
            PlaceholderIcon.Visibility = Visibility.Visible;
            if (!closed) { UpdateButtons(); RebuildGallery(); }
        }
    }

    private async Task ClearDocumentAsync()
    {
        documentCancellation.Cancel();
        await Task.WhenAll(thumbnailTasks);
        thumbnailTasks.Clear();
        ClearCards();
        document = null;
        pdfBytes = null;
        sourceStream?.Dispose();
        sourceStream = null;
        pageSizes.Clear();
        GalleryScroll.Visibility = FileCard.Visibility = Visibility.Collapsed;
        ChooseButton.Visibility = Visibility.Visible;
        PageCountLabel.Text = string.Empty;
        documentCancellation.Dispose();
        documentCancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
    }

    private void UpdateButtons()
    {
        if (!initialized) return;
        SettingsScroll.IsEnabled = !Busy;
        CloseButton.IsEnabled = !IsInserting;
        TileOptions.Visibility = Mode == PdfInsertMode.Tiles ? Visibility.Visible : Visibility.Collapsed;
        string? error = Mode == PdfInsertMode.Tiles ? PdfInsertLayout.ValidateTiles(pageSizes, WrapBox.Value) : null;
        LayoutHint.Text = error ?? (Direction == PdfInsertDirection.Vertical
            ? "Fill each column from top to bottom, then continue to the right."
            : "Fill each row from left to right, then continue below.");
        InsertButton.IsEnabled = !Busy && !closed && !lifetime.IsCancellationRequested && document is not null && pdfBytes is not null && error is null && canRetry;
        InsertButton.Content = IsInserting ? AppText.Get("Inserting_8941bee") : AppText.Get("InsertPDF_155b670");
    }

    private void Mode_Changed(object sender, RoutedEventArgs args) { if (initialized) { UpdateButtons(); RebuildGallery(); } }
    private void Direction_Changed(object sender, SelectionChangedEventArgs args)
    {
        if (!initialized) return;
        WrapBox.Header = Direction == PdfInsertDirection.Vertical ? AppText.Get("PagesPerColumn_7b8e986") : AppText.Get("PagesPerRow_07e7add");
        UpdateButtons();
        RebuildGallery();
    }
    private void Wrap_Changed(NumberBox sender, NumberBoxValueChangedEventArgs args) { if (initialized) { UpdateButtons(); RebuildGallery(); } }

    private void BeginInsert()
    {
        if (!InsertButton.IsEnabled || Busy || closed || lifetime.IsCancellationRequested) return;
        IsInserting = true;
        UpdateButtons();
        operations.Add(InsertAsync());
    }

    private async Task InsertAsync()
    {
        bool succeeded = false;
        ClearMessage();
        try
        {
            foreach (var card in cards.Values) card.Cancellation?.Cancel();
            await Task.WhenAll(thumbnailTasks);
            JsonObject payload;
            if (Mode == PdfInsertMode.Viewer)
            {
                payload = new() { ["kind"] = "pdfViewer", ["base64"] = Convert.ToBase64String(pdfBytes!), ["totalPages"] = pageSizes.Count };
                if (sceneX is { } x && sceneY is { } y) payload["position"] = new JsonObject { ["x"] = x, ["y"] = y };
            }
            else
            {
                JsonArray pages = [];
                long bytesCount = 0;
                for (int index = 0; index < pageSizes.Count; index++)
                {
                    lifetime.Token.ThrowIfCancellationRequested();
                    ProgressLabel.Text = AppText.Format("RenderingPageOf_5613947", index + 1, pageSizes.Count);
                    byte[] png = await RenderPageAsync(index, PdfInsertLayout.TileWidth, 2, lifetime.Token);
                    bytesCount += png.Length;
                    if (bytesCount > PdfInsertLayout.MaximumTileBytes)
                        throw new InvalidDataException("The page images exceed 32 MB. Choose PDF viewer instead.");
                    pages.Add(new JsonObject { ["imageData"] = "data:image/png;base64," + Convert.ToBase64String(png),
                        ["width"] = PdfInsertLayout.TileWidth, ["height"] = PdfInsertLayout.TileWidth * pageSizes[index].Height / pageSizes[index].Width });
                }
                payload = new() { ["kind"] = "pdfTiles", ["pages"] = pages,
                    ["direction"] = Direction == PdfInsertDirection.Vertical ? "vertical" : "horizontal", ["itemsPerLine"] = (int)WrapBox.Value };
            }
            lifetime.Token.ThrowIfCancellationRequested();
            ProgressLabel.Text = AppText.Get("InsertingPDF_b6fa86c");
            await insert(payload, lifetime.Token);
            succeeded = true;
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception exception)
        {
            canRetry = exception is not TimeoutException;
            if (!closed) ShowMessage(canRetry ? exception.Message : AppText.Get("TheCanvasHasNotConfirmed_c6ba6b5"), InfoBarSeverity.Error);
        }
        finally
        {
            IsInserting = false;
            if (!closed) { ProgressLabel.Text = string.Empty; UpdateButtons(); UpdateVisiblePages(); }
        }
        if (succeeded && !closed && !lifetime.IsCancellationRequested) CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private void File_DragOver(object sender, DragEventArgs args)
    {
        if (Busy || closed || !args.DataView.Contains(StandardDataFormats.StorageItems)) return;
        args.AcceptedOperation = DataPackageOperation.Copy;
        args.Handled = true;
    }
    private async void File_Drop(object sender, DragEventArgs args)
    {
        if (Busy || closed || !args.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var deferral = args.GetDeferral();
        args.Handled = true;
        try
        {
            var files = await args.DataView.GetStorageItemsAsync();
            if (closed || Busy) return;
            if (files.Count != 1 || files[0] is not StorageFile file || !file.FileType.Equals(".pdf", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Drop one PDF file to preview and insert it.");
            Task task = LoadFileAsync(file);
            operations.Add(task);
            await task;
        }
        catch (Exception exception) { if (!closed) ShowMessage(exception.Message, InfoBarSeverity.Error); }
        finally { deferral.Complete(); }
    }

    private void View_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (!initialized) return;
        bool compact = args.NewSize.Width < 700;
        BodyGrid.ColumnDefinitions[0].Width = compact ? new GridLength(1, GridUnitType.Star) : new GridLength(260);
        BodyGrid.ColumnDefinitions[1].Width = compact ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        BodyGrid.ColumnSpacing = compact ? 0 : 20;
        BodyGrid.RowSpacing = compact ? 16 : 0;
        Grid.SetRowSpan(SettingsScroll, compact ? 1 : 2);
        Grid.SetRow(PreviewPanel, compact ? 1 : 0);
        Grid.SetColumn(PreviewPanel, compact ? 0 : 1);
        Grid.SetRowSpan(PreviewPanel, compact ? 1 : 2);
        SettingsScroll.MaxHeight = compact ? Math.Clamp((args.NewSize.Height - 112) * 0.35, 64, 192) : double.PositiveInfinity;
        RebuildGallery();
    }

    private void ShowMessage(string message, InfoBarSeverity severity) { MessageBar.Message = message; MessageBar.Severity = severity; MessageBar.Visibility = Visibility.Visible; MessageBar.IsOpen = true; }
    private void ClearMessage() { MessageBar.IsOpen = false; MessageBar.Visibility = Visibility.Collapsed; }
    private void Message_Closed(InfoBar sender, InfoBarClosedEventArgs args) => MessageBar.Visibility = Visibility.Collapsed;
    private void Close_Click(object sender, RoutedEventArgs args) { if (!IsInserting) CloseRequested?.Invoke(this, EventArgs.Empty); }
    private void Insert_Click(object sender, RoutedEventArgs args) => BeginInsert();
    private void Cancel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) { args.Handled = true; if (!IsInserting) CloseRequested?.Invoke(this, EventArgs.Empty); }
    private void Insert_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        if (Busy || closed) return;
        // NumberBox commits edited text on focus loss; commit before testing or using the wrapping count.
        CloseButton.Focus(FocusState.Programmatic);
        UpdateButtons();
        BeginInsert();
    }
}
