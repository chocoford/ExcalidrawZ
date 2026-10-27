using System.Text.Json;
using System.Text.Json.Nodes;
using ExcalidrawZ.Canvas.Bridge;
using ExcalidrawZ.App.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private readonly Dictionary<string, TaskCompletionSource<JsonElement>> contentInsertRequests = [];
    private bool isInsertDialogOpen;
    private ContentDialog? mermaidInsertDialog;
    private ContentDialog? pdfInsertDialog;
    private ContentDialog? mathInsertDialog;

    private string? CurrentInsertContext => documentSyncSession.LoadedFileId ??
        (currentCollaborationRoom is { } room ? $"room:{room.RoomId}" : null);

    private bool HandleContentInsertReply(BridgeMessage message)
    {
        if (message.EventName is not (BridgeEvents.ContentInserted or BridgeEvents.BridgeError) ||
            message.CorrelationId is not { } id || !contentInsertRequests.TryGetValue(id, out var completion)) return false;
        if (message.EventName == BridgeEvents.BridgeError)
            completion.TrySetException(new InvalidOperationException(message.Payload.GetProperty("message").GetString()));
        else completion.TrySetResult(message.Payload);
        return true;
    }

    private async Task InsertContentAsync(string contextId, JsonObject payload, CancellationToken cancellationToken = default)
    {
        if (isDisposed || canvasHost is null || !ViewModel.IsCanvasReady || CurrentInsertContext != contextId)
            throw new InvalidOperationException("The target canvas has changed. Open the insertion dialog again.");
        payload["contextId"] = contextId;
        var message = BridgeMessage.Create(BridgeEvents.InsertContent, payload);
        TaskCompletionSource<JsonElement> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        contentInsertRequests.Add(message.MessageId, completion);
        try
        {
            canvasHost.Send(message);
            var result = await completion.Task.WaitAsync(TimeSpan.FromMinutes(3), cancellationToken);
            if (isDisposed || CurrentInsertContext != contextId || result.GetProperty("contextId").GetString() != contextId)
                throw new InvalidOperationException("The insertion acknowledgement does not match the target canvas.");
        }
        finally
        {
            contentInsertRequests.Remove(message.MessageId);
        }
    }

    private async void InsertContentMenu_Click(object sender, RoutedEventArgs e)
    {
        if (isInsertDialogOpen || exportDialog is not null || sender is not MenuFlyoutItem { Tag: string kind } ||
            !ViewModel.IsCanvasReady || CurrentInsertContext is not { } contextId) return;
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
                Title = "Could not insert content", Content = exception.Message, CloseButtonText = "Close",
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
            ViewModel.StatusText = "Mermaid inserted";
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
            ViewModel.StatusText = "Math inserted";
        });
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
            ViewModel.StatusText = "PDF inserted";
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
        catch (Exception exception) { if (!isDisposed) ViewModel.StatusText = "Could not open PDF: " + exception.Message; }
        finally { isInsertDialogOpen = false; }
    }

}
