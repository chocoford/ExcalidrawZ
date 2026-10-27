using ExcalidrawZ.Canvas.Input;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;

namespace ExcalidrawZ.App.Views;

public sealed partial class MermaidInsertView : UserControl, IAsyncDisposable
{
    private readonly MermaidPreviewSession preview = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly List<Task> previewTasks = [];
    private readonly Func<string, CancellationToken, Task> insert;
    private readonly DispatcherQueueTimer debounce;
    private CancellationTokenSource? previewCancellation;
    private Task? insertionTask;
    private bool initialized;
    private bool compact;
    private bool showingPreview;
    private bool closed;
    private bool canRetry = true;

    public MermaidInsertView(Func<string, CancellationToken, Task> insert)
    {
        this.insert = insert;
        InitializeComponent();
        debounce = DispatcherQueue.CreateTimer();
        debounce.Interval = TimeSpan.FromMilliseconds(350);
        debounce.IsRepeating = false;
        debounce.Tick += Debounce_Tick;
        initialized = true;
    }

    public event EventHandler? CloseRequested;
    public bool IsInserting { get; private set; }
    public void FocusEditor() => SourceBox.Focus(FocusState.Keyboard);

    public void Cancel()
    {
        debounce.Stop();
        if (!lifetime.IsCancellationRequested) lifetime.Cancel();
        previewCancellation?.Cancel();
    }

    public async ValueTask DisposeAsync()
    {
        if (closed) return;
        closed = true;
        Cancel();
        debounce.Tick -= Debounce_Tick;
        await Task.WhenAll(previewTasks);
        if (insertionTask is not null) await insertionTask;
        await CloseRendererAsync();
        lifetime.Dispose();
        GC.SuppressFinalize(this);
    }

    private void Source_Changed(object sender, TextChangedEventArgs args)
    {
        if (!initialized || closed || !preview.UpdateSource(SourceBox.Text)) return;
        MessageBar.IsOpen = false;
        MessageBar.Visibility = Visibility.Collapsed;
        SchedulePreview();
    }

    private void SchedulePreview()
    {
        debounce.Stop();
        previewCancellation?.Cancel();
        PreviewImage.Source = null;
        PreviewPlaceholder.Visibility = Visibility.Visible;
        bool render = preview.Source.Length > 0 && (!compact || showingPreview);
        PreviewRing.IsActive = render;
        PreviewRing.Visibility = render ? Visibility.Visible : Visibility.Collapsed;
        PreviewStatus.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 102, 102, 102));
        PreviewStatus.Text = render ? "Preparing preview..." : "Enter a Mermaid definition to see a preview.";
        UpdateButtons();
        if (render) debounce.Start();
    }

    private void Debounce_Tick(DispatcherQueueTimer sender, object args)
    {
        if (closed || lifetime.IsCancellationRequested || preview.Source.Length == 0) return;
        previewCancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        previewTasks.RemoveAll(task => task.IsCompleted);
        previewTasks.Add(RenderPreviewAsync(preview.CreateRequest(), previewCancellation));
    }

    private async Task RenderPreviewAsync(MermaidPreviewRequest request, CancellationTokenSource cancellation)
    {
        CancellationToken token = cancellation.Token;
        try
        {
            var image = await RenderDiagramAsync(request.Source, token);
            token.ThrowIfCancellationRequested();
            if (closed || !preview.Complete(request, succeeded: true)) return;
            PreviewImage.Source = image;
            PreviewPlaceholder.Visibility = Visibility.Collapsed;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception exception)
        {
            if (!closed && !token.IsCancellationRequested && preview.Complete(request, succeeded: false))
            {
                PreviewImage.Source = null;
                PreviewPlaceholder.Visibility = Visibility.Visible;
                PreviewStatus.Text = exception.Message;
                PreviewStatus.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 196, 43, 28));
            }
        }
        finally
        {
            if (ReferenceEquals(previewCancellation, cancellation))
            {
                previewCancellation = null;
                PreviewRing.IsActive = false;
                PreviewRing.Visibility = Visibility.Collapsed;
                if (!closed) UpdateButtons();
            }
            cancellation.Dispose();
        }
    }

    private void UpdateButtons()
    {
        InsertButton.IsEnabled = preview.CanInsert && !IsInserting && canRetry && !lifetime.IsCancellationRequested;
        SourceBox.IsReadOnly = IsInserting;
        CloseButton.IsEnabled = PasteButton.IsEnabled = InputTab.IsEnabled = PreviewTab.IsEnabled = !IsInserting;
        InsertRing.IsActive = IsInserting;
        InsertRing.Visibility = IsInserting ? Visibility.Visible : Visibility.Collapsed;
    }

    private void BeginInsert()
    {
        if (closed || lifetime.IsCancellationRequested || !InsertButton.IsEnabled || IsInserting) return;
        IsInserting = true;
        UpdateButtons();
        insertionTask = InsertAsync(preview.Source);
    }

    private async Task InsertAsync(string definition)
    {
        bool succeeded = false;
        MessageBar.IsOpen = false;
        try
        {
            await insert(definition, lifetime.Token);
            succeeded = true;
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception exception)
        {
            canRetry = exception is not TimeoutException;
            ShowMessage(canRetry ? exception.Message
                : "The canvas has not confirmed the insertion. Close this sheet and check the canvas before trying again.", InfoBarSeverity.Error);
        }
        finally
        {
            IsInserting = false;
            if (!closed) UpdateButtons();
        }
        if (succeeded && !closed && !lifetime.IsCancellationRequested) CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private async void Paste_Click(object sender, RoutedEventArgs args)
    {
        try
        {
            var clipboard = Clipboard.GetContent();
            if (!clipboard.Contains(StandardDataFormats.Text))
            {
                ShowMessage("The clipboard has no text.", InfoBarSeverity.Informational);
                return;
            }
            string text = await clipboard.GetTextAsync();
            if (closed || IsInserting || lifetime.IsCancellationRequested) return;
            if (text.Length > SourceBox.MaxLength)
                throw new InvalidOperationException("Use a Mermaid definition of at most 100,000 characters.");
            SourceBox.Text = text;
            SourceBox.SelectionStart = text.Length;
            SourceBox.Focus(FocusState.Keyboard);
        }
        catch (Exception exception) { if (!closed) ShowMessage(exception.Message, InfoBarSeverity.Error); }
    }

    private void ShowMessage(string message, InfoBarSeverity severity)
    {
        MessageBar.Message = message;
        MessageBar.Severity = severity;
        MessageBar.Visibility = Visibility.Visible;
        MessageBar.IsOpen = true;
    }

    private void View_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (!initialized) return;
        bool wasCompact = compact;
        compact = args.NewSize.Width < 680;
        PageTabs.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        ContentGrid.ColumnDefinitions[1].Width = new GridLength(compact ? 0 : 1, compact ? GridUnitType.Pixel : GridUnitType.Star);
        ContentGrid.ColumnSpacing = compact ? 0 : 16;
        Grid.SetColumn(PreviewPanel, compact ? 0 : 1);
        InputHeading.Visibility = PreviewHeading.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        InputPanel.RowSpacing = PreviewPanel.RowSpacing = compact ? 0 : 8;
        UpdatePages();
        if (compact != wasCompact && preview.Source.Length > 0)
        {
            preview.Invalidate();
            SchedulePreview();
        }
    }

    private void UpdatePages()
    {
        InputTab.IsChecked = !showingPreview;
        PreviewTab.IsChecked = showingPreview;
        InputPanel.Visibility = !compact || !showingPreview ? Visibility.Visible : Visibility.Collapsed;
        PreviewPanel.Visibility = !compact || showingPreview ? Visibility.Visible : Visibility.Collapsed;
    }

    private void InputTab_Click(object sender, RoutedEventArgs args) { showingPreview = false; UpdatePages(); }
    private void PreviewTab_Click(object sender, RoutedEventArgs args)
    {
        showingPreview = true;
        UpdatePages();
        if (!preview.CanInsert) SchedulePreview();
    }
    private void Insert_Click(object sender, RoutedEventArgs args) => BeginInsert();
    private void Close_Click(object sender, RoutedEventArgs args) { if (!IsInserting) CloseRequested?.Invoke(this, EventArgs.Empty); }
    private void Cancel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        if (!IsInserting) CloseRequested?.Invoke(this, EventArgs.Empty);
    }
    private void Insert_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) { args.Handled = true; BeginInsert(); }
    private void Message_Closed(InfoBar sender, InfoBarClosedEventArgs args) => MessageBar.Visibility = Visibility.Collapsed;
}
