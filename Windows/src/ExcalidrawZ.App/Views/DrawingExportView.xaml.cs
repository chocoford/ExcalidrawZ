using System.Text.Json;
using ExcalidrawZ.Domain.Documents;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;

namespace ExcalidrawZ.App.Views;

public enum DrawingExportRoute { Home, Image, File, Pdf }
public enum DrawingExportAction { Copy, Save, Share, Open, Print }

public sealed partial class DrawingExportView : UserControl
{
    private bool initialized;
    private bool hasSnapshot;
    private bool hasElements;
    private bool isRoom;
    private bool loading;
    private bool ready;
    private bool actionBusy;
    private readonly DispatcherQueueTimer feedbackTimer;

    public DrawingExportView(string name, bool collaboration)
    {
        InitializeComponent();
        feedbackTimer = DispatcherQueue.CreateTimer();
        feedbackTimer.Interval = TimeSpan.FromSeconds(3);
        feedbackTimer.IsRepeating = false;
        feedbackTimer.Tick += FeedbackTimer_Tick;
        FileNameBox.Text = name;
        PdfPreview.OpenRequested += (_, _) => ActionRequested?.Invoke(this, DrawingExportAction.Open);
        PdfPreview.RetryRequested += (_, _) => RetryRequested?.Invoke(this, EventArgs.Empty);
        isRoom = collaboration;
        if (isRoom) { ArchiveIcon.Glyph = "\uE71B"; ArchiveLabel.Text = AppText.Get("Invite"); }
        initialized = true;
        SetLoading(AppText.Get("PreparingDrawing"));
    }

    public event EventHandler? CloseRequested;
    public event EventHandler? OptionsChanged;
    public event EventHandler? RetryRequested;
    public event EventHandler? InviteRequested;
    public event EventHandler? ArchiveRequested;
    public event EventHandler? CancelPngRequested;
    public event EventHandler<DrawingExportAction>? ActionRequested;
    public DrawingExportRoute Route { get; private set; }
    public string Format => FormatBox.SelectedIndex == 1 ? "svg" : "png";
    public string Theme => AppearanceBox.SelectedIndex == 1 ? "dark" : "light";
    public bool WithBackground => BackgroundBox.IsChecked == true;
    public bool EmbedScene => EditableBox.IsChecked == true;
    public int ExportScale => ScaleBox.SelectedIndex + 1;
    public DrawingPdfOptions PdfOptions => PdfPaperBox.SelectedIndex == 4 ? DrawingPdfOptions.OriginalDrawing : new(
        Paper: (DrawingPdfPaper)Math.Max(0, PdfPaperBox.SelectedIndex),
        Orientation: PdfOrientationBox.SelectedIndex == 1 ? DrawingPdfOrientation.Landscape : DrawingPdfOrientation.Portrait,
        Pagination: PdfPaginationBox.SelectedIndex == 1 ? DrawingPdfPagination.Tile : DrawingPdfPagination.Fit,
        MarginInches: PdfMarginsBox.SelectedIndex switch { 1 => 0.25, 2 => 0, _ => 0.5 },
        ScalePercent: double.IsFinite(PdfScaleBox.Value) ? Math.Clamp(PdfScaleBox.Value, 10, 400) : 100);
    public string FileName => FileNameBox.Text;
    public bool IsActionBusy => actionBusy;
    public string FileExtension => Route switch
    {
        DrawingExportRoute.Image => (EmbedScene ? ".excalidraw" : string.Empty) + "." + Format,
        DrawingExportRoute.Pdf => ".pdf",
        _ => ".excalidraw",
    };

    public void SetSnapshot(JsonElement document)
    {
        hasSnapshot = true;
        hasElements = document.TryGetProperty("elements", out var elements) && elements.EnumerateArray().Any(element =>
            !element.TryGetProperty("isDeleted", out var deleted) || deleted.ValueKind != JsonValueKind.True);
        loading = false;
        UpdateProgressVisibility();
        ClearMessages();
        RetryButton.Visibility = Visibility.Collapsed;
        UpdateButtons();
    }

    public void SetLoading(string message)
    {
        loading = true;
        ready = false;
        if (Route == DrawingExportRoute.Pdf)
            PdfPreview.Prepare(message);
        ClearMessages();
        RetryButton.Visibility = Visibility.Collapsed;
        Progress.IsIndeterminate = true;
        ProgressText.Text = message;
        UpdateProgressVisibility();
        UpdateButtons();
    }

    public void SetReady(BitmapImage? preview = null)
    {
        ready = true;
        loading = false;
        if (preview is not null)
        {
            PreviewImage.Source = preview;
        }
        UpdateProgressVisibility();
        UpdateButtons();
    }

    public void SetPngDimensions(int width = 0, int height = 0)
    {
        PngDimensionsText.Visibility = width > 0 && height > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (PngDimensionsText.Visibility == Visibility.Visible)
            PngDimensionsText.Text = AppText.Format("NativePngDimensions", width, height);
    }

    public void SetNativePngPreview(BitmapImage? image)
    {
        PreviewImage.Source = image;
        SetReady();
    }

    public void SetNativePngProgress(double fraction, bool transferring)
    {
        NativePngProgressPanel.Visibility = Visibility.Visible;
        DataActions.Visibility = Visibility.Collapsed;
        CancelPngExportButton.Content = AppText.Get("Cancel");
        NativePngProgressBar.Value = Math.Clamp(fraction, 0, 1) * 100;
        NativePngProgressText.Text = $"{AppText.Get(transferring ? "SavingTheFile_6eaca5a" : "ExportImage")} · {fraction:P0}";
    }

    public void EndNativePngProgress()
    {
        NativePngProgressPanel.Visibility = Visibility.Collapsed;
        DataActions.Visibility = Route == DrawingExportRoute.Home ? Visibility.Collapsed : Visibility.Visible;
    }
    private void CancelPngExport_Click(object sender, RoutedEventArgs args) => CancelPngRequested?.Invoke(this, EventArgs.Empty);

    public void ShowMessage(string message, InfoBarSeverity severity = InfoBarSeverity.Success)
    {
        ClearMessages();
        if (severity == InfoBarSeverity.Success)
        {
            SuccessText.Text = message;
            SuccessFeedback.Visibility = Visibility.Visible;
            feedbackTimer.Start();
            if (AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
                FrameworkElementAutomationPeer.CreatePeerForElement(SuccessText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            return;
        }
        if (Route == DrawingExportRoute.Pdf)
        {
            PdfPreview.ShowMessage(message, severity);
            return;
        }
        MessageBar.Message = message;
        MessageBar.Severity = severity;
        MessageBar.Visibility = Visibility.Visible;
        MessageBar.IsOpen = true;
    }

    public void ShowError(string message)
    {
        loading = false;
        ready = false;
        UpdateProgressVisibility();
        if (Route == DrawingExportRoute.Pdf) PdfPreview.ShowError(message);
        else ShowMessage(message, InfoBarSeverity.Error);
        RetryButton.Visibility = Route == DrawingExportRoute.Pdf ? Visibility.Collapsed : Visibility.Visible;
        UpdateButtons();
    }

    public void SetActionBusy(bool busy)
    {
        actionBusy = busy;
        if (busy) ClearMessages();
        UpdateButtons();
    }

    private void ClearMessages()
    {
        feedbackTimer.Stop();
        SuccessText.Text = string.Empty;
        SuccessFeedback.Visibility = Visibility.Collapsed;
        MessageBar.IsOpen = false;
        MessageBar.Visibility = Visibility.Collapsed;
        PdfPreview.ClearMessage();
    }

    private void FeedbackTimer_Tick(DispatcherQueueTimer sender, object args)
    {
        SuccessText.Text = string.Empty;
        SuccessFeedback.Visibility = Visibility.Collapsed;
    }

    private void UpdateProgressVisibility()
    {
        bool preparingSnapshot = loading && Route == DrawingExportRoute.Home;
        PreparationRing.IsActive = preparingSnapshot;
        PreparationRing.Visibility = preparingSnapshot ? Visibility.Visible : Visibility.Collapsed;
        bool updatingImage = loading && Route == DrawingExportRoute.Image;
        PreviewProgressRing.IsActive = updatingImage;
        PreviewProgressRing.Visibility = updatingImage ? Visibility.Visible : Visibility.Collapsed;
        ProgressPanel.Visibility = loading && !preparingSnapshot && Route is not (DrawingExportRoute.Image or DrawingExportRoute.Pdf)
            ? Visibility.Visible : Visibility.Collapsed;
    }

    public void UpdateArchiveProgress(int completed, int total)
    {
        ProgressPanel.Visibility = Visibility.Visible;
        Progress.IsIndeterminate = false;
        Progress.Maximum = Math.Max(1, total);
        Progress.Value = completed;
        ProgressText.Text = AppText.Format("ExportingOfDrawings_2691f19", completed, total);
    }

    public void EndArchiveProgress() => ProgressPanel.Visibility = Visibility.Collapsed;

    public async Task CloseAsync()
    {
        feedbackTimer.Stop();
        feedbackTimer.Tick -= FeedbackTimer_Tick;
        await PdfPreview.DisposeAsync();
        PdfWebView.Close();
    }

    public void ShowRoute(DrawingExportRoute route)
    {
        Route = route;
        PrintButton.Visibility = route == DrawingExportRoute.Pdf ? Visibility.Visible : Visibility.Collapsed;
        ready = false;
        loading = false;
        UpdateProgressVisibility();
        ClearMessages();
        RetryButton.Visibility = ProgressPanel.Visibility = Visibility.Collapsed;
        BackButton.Visibility = route == DrawingExportRoute.Home ? Visibility.Collapsed : Visibility.Visible;
        RootActions.Visibility = route == DrawingExportRoute.Home ? Visibility.Visible : Visibility.Collapsed;
        OptionsScroll.Visibility = route == DrawingExportRoute.Pdf ? Visibility.Collapsed : Visibility.Visible;
        PdfContent.Visibility = route == DrawingExportRoute.Pdf ? Visibility.Visible : Visibility.Collapsed;
        PdfPreview.Prepare(AppText.Get("GeneratingPdf"));
        DetailContent.Visibility = DataActions.Visibility = route == DrawingExportRoute.Home ? Visibility.Collapsed : Visibility.Visible;
        ImageOptions.Visibility = route == DrawingExportRoute.Image ? Visibility.Visible : Visibility.Collapsed;
        FileIcon.Visibility = route == DrawingExportRoute.File ? Visibility.Visible : Visibility.Collapsed;
        PreviewImage.Source = null;
        PreviewImage.Visibility = route == DrawingExportRoute.Image ? Visibility.Visible : Visibility.Collapsed;
        PdfWebView.Visibility = route == DrawingExportRoute.Pdf ? Visibility.Visible : Visibility.Collapsed;
        Heading.Text = AppText.Get(route switch
        {
            DrawingExportRoute.Image => "ExportImage",
            DrawingExportRoute.File => "ExportDrawing",
            DrawingExportRoute.Pdf => "ExportPdf",
            _ => "Export",
        });
        ToolTipService.SetToolTip(SaveButton, SaveLabel.Text);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(SaveButton, SaveLabel.Text);
        FileExtensionText.Text = FileExtension;
        UpdateActionLabels();
        UpdateButtons();
        OptionsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void DrawingExportView_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (!initialized) return;
        bool compact = args.NewSize.Width < 360;
        int columns = compact ? 2 : 4;
        if (RootActions.ColumnDefinitions.Count != columns)
        {
            RootActions.ColumnDefinitions.Clear();
            for (int index = 0; index < columns; index++)
                RootActions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }
        RootActions.RowSpacing = compact ? 8 : 0;
        Grid.SetRow(PdfRouteButton, compact ? 1 : 0);
        Grid.SetColumn(PdfRouteButton, compact ? 0 : 2);
        Grid.SetRow(ArchiveRouteButton, compact ? 1 : 0);
        Grid.SetColumn(ArchiveRouteButton, compact ? 1 : 3);
        bool stackedPdf = args.NewSize.Width < 680;
        PdfContent.ColumnDefinitions[1].Width = new GridLength(stackedPdf ? 0 : 236);
        PdfContent.ColumnSpacing = stackedPdf ? 0 : 20;
        PdfContent.RowSpacing = stackedPdf ? 16 : 0;
        Grid.SetColumn(PdfSettingsScroll, stackedPdf ? 0 : 1);
        Grid.SetRowSpan(PdfSettingsScroll, stackedPdf ? 1 : 2);
        Grid.SetRow(PdfPreview, stackedPdf ? 1 : 0);
        Grid.SetRowSpan(PdfPreview, stackedPdf ? 1 : 2);
        PdfSettingsScroll.MaxHeight = stackedPdf ? Math.Clamp((args.NewSize.Height - 112) * 0.35, 64, 176) : double.PositiveInfinity;
        UpdateActionLabels();
    }

    private void UpdateActionLabels()
    {
        Visibility visibility = ActualWidth >= 320 ? Visibility.Visible : Visibility.Collapsed;
        CopyLabel.Visibility = SaveLabel.Visibility = ShareLabel.Visibility = visibility;
    }

    private void UpdateButtons()
    {
        ImageRouteButton.IsEnabled = PdfRouteButton.IsEnabled = hasSnapshot && hasElements && !loading && !actionBusy;
        FileRouteButton.IsEnabled = ArchiveRouteButton.IsEnabled = hasSnapshot && !loading && !actionBusy;
        BackButton.IsEnabled = CloseButton.IsEnabled = !actionBusy;
        FileNameBox.IsEnabled = FormatBox.IsEnabled = BackgroundBox.IsEnabled = EditableBox.IsEnabled = !actionBusy;
        ScaleBox.IsEnabled = AppearanceBox.IsEnabled = !actionBusy && Format == "png";
        PdfSettingsScroll.IsEnabled = !actionBusy;
        bool canAct = !actionBusy && !loading && ready && !string.IsNullOrWhiteSpace(FileNameBox.Text);
        CopyButton.IsEnabled = SaveButton.IsEnabled = ShareButton.IsEnabled = PrintButton.IsEnabled = canAct;
        if (Route == DrawingExportRoute.Pdf) PdfPreview.SetExportReady(canAct);
    }

    private void RouteButton_Click(object sender, RoutedEventArgs args)
    {
        if (sender is not Button { Tag: string tag }) return;
        if (tag == "Archive")
        {
            if (isRoom) InviteRequested?.Invoke(this, EventArgs.Empty);
            else ArchiveRequested?.Invoke(this, EventArgs.Empty);
            return;
        }
        if (!Enum.TryParse(tag, out DrawingExportRoute route)) return;
        ShowRoute(route);
    }
    private void BackButton_Click(object sender, RoutedEventArgs args) => ShowRoute(DrawingExportRoute.Home);
    private void CloseButton_Click(object sender, RoutedEventArgs args) => CloseRequested?.Invoke(this, EventArgs.Empty);
    private void RetryButton_Click(object sender, RoutedEventArgs args) => RetryRequested?.Invoke(this, EventArgs.Empty);
    private void FileNameBox_TextChanged(object sender, TextChangedEventArgs args) { if (initialized) UpdateButtons(); }
    private void Option_Changed(object sender, SelectionChangedEventArgs args) => ChangeOptions();
    private void Option_Click(object sender, RoutedEventArgs args) => ChangeOptions();
    private void PdfOption_Changed(object sender, SelectionChangedEventArgs args) => ChangePdfOptions();
    private void PdfScale_Changed(NumberBox sender, NumberBoxValueChangedEventArgs args) => ChangePdfOptions();
    private void ChangePdfOptions()
    {
        if (!initialized) return;
        bool drawingSize = PdfPaperBox.SelectedIndex == 4;
        bool tile = !drawingSize && PdfPaginationBox.SelectedIndex == 1;
        PdfOrientationBox.IsEnabled = PdfMarginsBox.IsEnabled = PdfPaginationBox.IsEnabled = !drawingSize;
        PdfScaleRow.Visibility = tile ? Visibility.Visible : Visibility.Collapsed;
        PdfLayoutHint.Text = AppText.Get(drawingSize ? "PdfDrawingHint" : tile ? "PdfTileHint" : "PdfOnePageHint");
        PdfPaperDetails.Text = drawingSize ? AppText.Get("PdfCanvasProportions") : PaperDimensions(PdfOptions);
        if (Route == DrawingExportRoute.Pdf) OptionsChanged?.Invoke(this, EventArgs.Empty);
    }
    private static string PaperDimensions(DrawingPdfOptions options)
    {
        var size = options.PaperSizeInches;
        return AppText.Format("Mm_cad4077", size.Width * 25.4, size.Height * 25.4);
    }
    private void ChangeOptions()
    {
        if (!initialized) return;
        ScaleBox.IsEnabled = Format == "png";
        AppearanceBox.IsEnabled = Format == "png";
        FileExtensionText.Text = FileExtension;
        OptionsChanged?.Invoke(this, EventArgs.Empty);
    }
    private void ActionButton_Click(object sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: string tag } && Enum.TryParse(tag, out DrawingExportAction action)) ActionRequested?.Invoke(this, action);
    }
}
