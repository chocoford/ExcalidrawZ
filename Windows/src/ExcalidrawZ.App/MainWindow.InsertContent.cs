using System.Text.Json;
using System.Text.Json.Nodes;
using ExcalidrawZ.Canvas.Bridge;
using ExcalidrawZ.App.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private bool isInsertDialogOpen;
    private ContentDialog? mermaidInsertDialog;
    private ContentDialog? pdfInsertDialog;
    private ContentDialog? mathInsertDialog;

    private string? CurrentInsertContext => CurrentDeletedDrawing is null
        ? documentSyncSession.LoadedFileId ?? (currentCollaborationRoom is { } room ? $"room:{room.RoomId}" : null)
        : null;

    private async Task InsertContentAsync(string contextId, JsonObject payload, CancellationToken cancellationToken = default)
    {
        if (isDisposed || canvasHost is null || !ViewModel.IsCanvasReady || CurrentInsertContext != contextId)
            throw new InvalidOperationException(AppText.Get("TheTargetCanvasHasChanged_38b894b"));
        payload["contextId"] = contextId;
        var message = BridgeMessage.Create(BridgeEvents.InsertContent, payload);
        var result = await canvasHost.Client.RequestAsync(message, BridgeEvents.ContentInserted, TimeSpan.FromMinutes(3), cancellationToken);
        if (isDisposed || CurrentInsertContext != contextId || result.GetProperty("contextId").GetString() != contextId)
            throw new InvalidOperationException(AppText.Get("TheInsertionAcknowledgementDoesNot_e00f7f5"));
    }

    private async void InsertContentMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: string kind }) await ShowInsertContentAsync(kind);
    }

    private async Task ShowInsertContentAsync(string kind)
    {
        if (!CanUseCanvasMenuCommands || CurrentInsertContext is not { } contextId) return;
        isInsertDialogOpen = true;
        try
        {
            if (kind == "mermaid") await ShowMermaidInsertDialogAsync(contextId);
            else if (kind == "pdf") await ShowPdfInsertDialogAsync(contextId);
            else await ShowMathInsertDialogAsync(contextId);
        }
        catch (OperationCanceledException) when (isDisposed) { }
        catch (Exception exception)
        {
            if (isDisposed) return;
            ContentDialog error = new()
            {
                XamlRoot = RootGrid.XamlRoot, RequestedTheme = RootGrid.ActualTheme,
                Title = AppText.Get("CouldNotInsertContent_00baf3d"), Content = exception.Message, CloseButtonText = AppText.Get("Close"),
            };
            await error.ShowAsync();
        }
        finally
        {
            isInsertDialogOpen = false;
        }
    }

    private async Task ShowMermaidInsertDialogAsync(string contextId)
    {
        if (RootGrid.XamlRoot is not { } xamlRoot) return;
        MermaidInsertView content = new(async (definition, token) =>
        {
            await InsertContentAsync(contextId, new JsonObject { ["kind"] = "mermaid", ["source"] = definition }, token);
            ViewModel.StatusText = AppText.Get("MermaidInserted_37d293b");
        });
        ContentDialog dialog = new()
        {
            XamlRoot = xamlRoot, RequestedTheme = RootGrid.ActualTheme, Content = content,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch,
        };
        dialog.Resources["ContentDialogMaxWidth"] = 1000d;
        dialog.Resources["ContentDialogMinWidth"] = 280d;
        mermaidInsertDialog = dialog;
        void UpdateLayout()
        {
            content.Width = Math.Max(232, Math.Min(952, xamlRoot.Size.Width - 112));
            content.Height = Math.Max(200, Math.Min(560, xamlRoot.Size.Height - 128));
        }
        void RootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => UpdateLayout();
        UpdateLayout();
        content.CloseRequested += (_, _) => dialog.Hide();
        dialog.Closing += (_, args) => { if (content.IsInserting && !isDisposed) args.Cancel = true; };
        dialog.Closed += (_, _) => content.Cancel();
        dialog.Opened += (_, _) => content.FocusEditor();
        xamlRoot.Changed += RootChanged;
        try { await dialog.ShowAsync(); }
        finally
        {
            xamlRoot.Changed -= RootChanged;
            await content.DisposeAsync();
            mermaidInsertDialog = null;
        }
    }

    private async Task ShowMathInsertDialogAsync(string contextId)
    {
        if (RootGrid.XamlRoot is not { } xamlRoot) return;
        var color = CanvasBackgroundColorPicker.Color;
        MathInsertView content = new($"#{color.R:x2}{color.G:x2}{color.B:x2}", GetEffectiveTheme() == "dark", async (payload, token) =>
        {
            await InsertContentAsync(contextId, payload, token);
            ViewModel.StatusText = AppText.Get("MathInserted_ea75f40");
        });
        if (PrivateServiceConfiguration.AiConfigured || SelectedByokProfile is not null) content.ConfigureGeneration(GenerateLatexAsync);
        ContentDialog dialog = new()
        {
            XamlRoot = xamlRoot, RequestedTheme = RootGrid.ActualTheme, Content = content,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch,
        };
        dialog.Resources["ContentDialogMaxWidth"] = 1000d;
        dialog.Resources["ContentDialogMinWidth"] = 280d;
        mathInsertDialog = dialog;
        void UpdateLayout()
        {
            content.Width = Math.Max(232, Math.Min(952, xamlRoot.Size.Width - 112));
            content.Height = Math.Max(200, Math.Min(640, xamlRoot.Size.Height - 128));
        }
        void RootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => UpdateLayout();
        UpdateLayout();
        content.CloseRequested += (_, _) => dialog.Hide();
        dialog.Closing += (_, args) => { if (content.IsInserting && !isDisposed) args.Cancel = true; };
        dialog.Closed += (_, _) => content.Cancel();
        dialog.Opened += (_, _) => content.FocusEditor();
        xamlRoot.Changed += RootChanged;
        try { await dialog.ShowAsync(); }
        finally
        {
            xamlRoot.Changed -= RootChanged;
            await content.DisposeAsync();
            mathInsertDialog = null;
        }
    }

    private async Task ShowPdfInsertDialogAsync(string contextId, PdfInsertSource? source = null)
    {
        if (RootGrid.XamlRoot is not { } xamlRoot) return;
        PdfInsertView content = new(WinRT.Interop.WindowNative.GetWindowHandle(this), async (payload, token) =>
        {
            await InsertContentAsync(contextId, payload, token);
            ViewModel.StatusText = AppText.Get("PDFInserted_9bcf1d8");
        });
        ContentDialog dialog = new()
        {
            XamlRoot = xamlRoot, RequestedTheme = RootGrid.ActualTheme, Content = content,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch,
        };
        dialog.Resources["ContentDialogMaxWidth"] = 1000d;
        dialog.Resources["ContentDialogMinWidth"] = 280d;
        pdfInsertDialog = dialog;
        void UpdateLayout()
        {
            content.Width = Math.Max(232, Math.Min(952, xamlRoot.Size.Width - 112));
            content.Height = Math.Max(200, Math.Min(640, xamlRoot.Size.Height - 128));
            content.RefreshPreview();
        }
        void RootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => UpdateLayout();
        UpdateLayout();
        content.CloseRequested += (_, _) => dialog.Hide();
        dialog.Closing += (_, args) => { if (content.IsInserting && !isDisposed) args.Cancel = true; };
        dialog.Closed += (_, _) => content.Cancel();
        if (source is not null) dialog.Opened += (_, _) => content.LoadSource(source);
        xamlRoot.Changed += RootChanged;
        try { await dialog.ShowAsync(); }
        finally
        {
            xamlRoot.Changed -= RootChanged;
            await content.DisposeAsync();
            pdfInsertDialog = null;
        }
    }

    private async Task HandlePdfDropAsync(JsonElement payload)
    {
        if (isDisposed || currentPage != MainPage.Canvas || pendingDocumentLoad is not null || isInsertDialogOpen || exportDialog is not null || !ViewModel.IsCanvasReady ||
            CurrentInsertContext is not { } context || payload.GetProperty("contextId").GetString() != context) return;
        isInsertDialogOpen = true;
        try
        {
            byte[] bytes = Convert.FromBase64String(payload.GetProperty("base64").GetString()!);
            PdfInsertSource source = new(payload.GetProperty("fileName").GetString()!, bytes,
                payload.GetProperty("sceneX").GetDouble(), payload.GetProperty("sceneY").GetDouble());
            await ShowPdfInsertDialogAsync(context, source);
        }
        catch (Exception exception) { if (!isDisposed) ViewModel.StatusText = AppText.Get("CouldNotOpenPDF_f55236d") + exception.Message; }
        finally { isInsertDialogOpen = false; }
    }

}
