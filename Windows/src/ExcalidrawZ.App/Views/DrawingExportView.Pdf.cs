using System.Text;
using System.Text.Json;
using ExcalidrawZ.Canvas.Hosting;
using ExcalidrawZ.Domain.Documents;
using Microsoft.Web.WebView2.Core;
using Windows.Data.Pdf;
using Windows.Storage.Streams;

namespace ExcalidrawZ.App.Views;

public sealed partial class DrawingExportView
{
    private bool pdfInitialized;
    private PdfExportNavigation? pdfNavigation;
    private IRandomAccessStream? pdfHtmlContent;

    public void ShowPrintDialog()
    {
        if (Route != DrawingExportRoute.Pdf || !ready || PdfWebView.CoreWebView2 is not { } core)
            throw new InvalidOperationException("Wait for the PDF to finish preparing before printing.");
        core.ShowPrintUI(CoreWebView2PrintDialogKind.System);
    }

    public async Task<byte[]> CreatePdfAsync(string svg, DrawingPdfOptions options, CancellationToken token)
    {
        DrawingPdfDocument document = DrawingPdfDocument.FromSvg(svg, options);
        await PdfWebView.EnsureCoreWebView2Async();
        token.ThrowIfCancellationRequested();
        CoreWebView2 core = PdfWebView.CoreWebView2;
        InitializePdfRenderer(core);
        using InMemoryRandomAccessStream html = new();
        using (DataWriter writer = new(html.GetOutputStreamAt(0)))
        {
            writer.WriteBytes(Encoding.UTF8.GetBytes(document.Html));
            await writer.StoreAsync().AsTask(token);
            writer.DetachStream();
        }
        html.Seek(0);
        PdfExportNavigation navigation = new();
        pdfNavigation = navigation;
        pdfHtmlContent = html;
        string stage = "loading the drawing";
        TaskCompletionSource loaded = new(TaskCreationOptions.RunContinuationsAsynchronously);
        void Completed(CoreWebView2 _, CoreWebView2NavigationCompletedEventArgs args)
        {
            if (!navigation.IsCurrent(args.NavigationId)) return;
            if (args.IsSuccess) loaded.TrySetResult();
            else loaded.TrySetException(new IOException($"Could not generate the PDF: the drawing page could not load ({args.WebErrorStatus})."));
        }
        core.NavigationCompleted += Completed;
        try
        {
            // Serve the HTML directly: NavigateToString has a 2 MB limit, including embedded images and fonts.
            core.Navigate(navigation.DocumentUri.AbsoluteUri);
            await loaded.Task.WaitAsync(TimeSpan.FromSeconds(30), token);
            stage = "loading fonts";
            string readyMessage = JsonSerializer.Serialize(Guid.NewGuid().ToString("N"));
            TaskCompletionSource fontsReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
            void FontsReady(CoreWebView2 _, CoreWebView2WebMessageReceivedEventArgs args)
            {
                if (navigation.IsDocumentUri(args.Source) && args.WebMessageAsJson == readyMessage) fontsReady.TrySetResult();
            }
            core.WebMessageReceived += FontsReady;
            try
            {
                await core.ExecuteScriptAsync($"document.fonts.ready.then(() => window.chrome.webview.postMessage({readyMessage}));");
                await fontsReady.Task.WaitAsync(TimeSpan.FromSeconds(30), token);
            }
            finally { core.WebMessageReceived -= FontsReady; }
            stage = "printing the drawing";
            CoreWebView2PrintSettings settings = core.Environment.CreatePrintSettings();
            settings.PageWidth = document.WidthInches;
            settings.PageHeight = document.HeightInches;
            // Page dimensions already include orientation, margins and drawing scale in the print document.
            settings.Orientation = CoreWebView2PrintOrientation.Portrait;
            settings.ScaleFactor = 1;
            settings.MarginTop = settings.MarginBottom = settings.MarginLeft = settings.MarginRight = 0;
            settings.ShouldPrintBackgrounds = true;
            settings.ShouldPrintHeaderAndFooter = false;
            using IRandomAccessStream pdfStream = await core.PrintToPdfStreamAsync(settings);
            token.ThrowIfCancellationRequested();
            if (pdfStream.Size == 0 || pdfStream.Size > int.MaxValue) throw new IOException("The PDF renderer returned an empty or unsupported file.");
            stage = "validating the PDF";
            pdfStream.Seek(0);
            PdfDocument pdf = await PdfDocument.LoadFromStreamAsync(pdfStream).AsTask(token);
            if (pdf.PageCount == 0) throw new IOException("The generated PDF contains no pages.");
            if (pdf.PageCount != document.PageCount)
                throw new IOException("The PDF renderer produced an unexpected page layout. Try different paper or pagination settings.");
            pdfStream.Seek(0);
            using Stream source = pdfStream.AsStreamForRead();
            using MemoryStream bytes = new();
            await source.CopyToAsync(bytes, token);
            token.ThrowIfCancellationRequested();
            return bytes.ToArray();
        }
        catch (TimeoutException exception)
        {
            throw new IOException($"PDF generation timed out while {stage}. Try again.", exception);
        }
        catch (Exception exception) when (exception is not OperationCanceledException and not IOException)
        {
            throw new IOException($"Could not generate the PDF while {stage}: {exception.Message}", exception);
        }
        finally
        {
            core.NavigationCompleted -= Completed;
            pdfHtmlContent = null;
            pdfNavigation = null;
            if (token.IsCancellationRequested) core.Stop();
        }
    }

    private void InitializePdfRenderer(CoreWebView2 core)
    {
        if (pdfInitialized) return;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsWebMessageEnabled = true;
        core.AddWebResourceRequestedFilter("https://drawing-export.excalidrawz.invalid/*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, args) =>
        {
            bool allowed = pdfNavigation?.IsDocumentUri(args.Request.Uri) == true && pdfHtmlContent is not null;
            args.Response = core.Environment.CreateWebResourceResponse(allowed ? pdfHtmlContent : null,
                allowed ? 200 : 403, allowed ? "OK" : "Forbidden", "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store\r\n");
        };
        core.NavigationStarting += (_, args) =>
        {
            if (pdfNavigation?.TryStart(args.Uri, args.NavigationId) != true && args.Uri != "about:blank") args.Cancel = true;
        };
        core.NewWindowRequested += (_, args) => args.Handled = true;
        core.DownloadStarting += (_, args) => args.Cancel = true;
        pdfInitialized = true;
    }

    public Task LoadPdfPreviewAsync(byte[] bytes, CancellationToken token) => PdfPreview.LoadAsync(bytes, token);

    public void ShowPdfPreviewFailure(string message) => PdfPreview.ShowUnavailable(message);
}
