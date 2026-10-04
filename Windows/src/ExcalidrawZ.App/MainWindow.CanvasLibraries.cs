using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using ExcalidrawZ.App.Views;
using ExcalidrawZ.Canvas.Bridge;
using ExcalidrawZ.Domain.Libraries;
using ExcalidrawZ.Storage.Libraries;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private readonly CanvasLibraryStore canvasLibraryStore = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ExcalidrawZ", "libraries", "collections.json"));
    private readonly Dictionary<string, TaskCompletionSource<JsonElement>> libraryPreviewRequests = [];
    private readonly HashSet<string> failedLibraryPreviews = [];
    private CancellationTokenSource libraryPreviewCancellation = new();
    private CancellationTokenSource? importLibraryCancellation;
    private IReadOnlyList<CanvasLibrary> canvasLibraries = [];
    private bool areCanvasLibrariesValid;
    private bool isLibraryActionRunning;
    private bool isGeneratingLibraryPreviews;
    private string? libraryDragContextId;
    private string? libraryDragItemKey;

    private void InitializeCanvasLibraries()
    {
        CanvasLibrariesPanel.ItemMenuFactory = CreateCanvasLibraryItemMenu;
        CanvasLibrariesPanel.SectionMenuFactory = CreateCanvasLibrarySectionMenu;
        CanvasLibrariesPanel.ImportRequested += (_, _) => _ = RunLibraryActionAsync(BrowseCanvasLibrariesAsync);
        CanvasLibrariesPanel.BrowseRequested += (_, _) => _ = RunLibraryActionAsync(BrowseCanvasLibrariesAsync);
        CanvasLibrariesPanel.ItemInvoked += (_, item) => _ = RunLibraryActionAsync(() => InsertLibraryItemAsync(item));
        CanvasLibrariesPanel.FilesDropped += (_, paths) => _ = RunLibraryActionAsync(() => ImportCanvasLibraryFilesAsync(paths));
        CanvasLibrariesPanel.SelectionChanged += (_, _) => UpdateCanvasLibraryHeader();
        CanvasLibrariesPanel.PreviewsRequested += (_, _) => QueueLibraryPreviews();
        CanvasLibrariesPanel.CanStartItemDrag = () => !isDisposed && !isLibraryActionRunning &&
            ViewModel.IsCanvasReady && currentPage == MainPage.Canvas && pendingDocumentLoad is null &&
            CurrentInsertContext is not null;
        CanvasLibrariesPanel.ItemDragStarted += (_, item) =>
        {
            libraryDragContextId = CurrentInsertContext;
            libraryDragItemKey = item.Key;
            CanvasLibraryDropTarget.Visibility = Visibility.Visible;
        };
        CanvasLibrariesPanel.ItemDragCompleted += (_, _) => ClearCanvasLibraryDragState();
        try { canvasLibraries = canvasLibraryStore.Load(); areCanvasLibrariesValid = true; }
        catch (Exception exception) { CanvasLibrariesPanel.ShowError($"Could not load the saved libraries: {exception.Message}"); }
        CanvasLibrariesPanel.SetLibraries(canvasLibraries);
        UpdateCanvasLibraryHeader();
    }

    private async Task RunLibraryActionAsync(Func<Task> action)
    {
        if (isDisposed || isLibraryActionRunning || !areCanvasLibrariesValid) return;
        isLibraryActionRunning = true;
        UpdateCanvasLibraryHeader();
        try { await action(); }
        catch (Exception exception)
        {
            if (!isDisposed) { CanvasLibrariesPanel.ShowError(exception.Message); ViewModel.StatusText = $"Library action failed: {exception.Message}"; }
        }
        finally { isLibraryActionRunning = false; if (!isDisposed) UpdateCanvasLibraryHeader(); }
    }

    private void UpdateCanvasLibraryHeader()
    {
        bool visible = activeTrailingSidebarTab == TrailingSidebarTab.Library;
        LibrarySelectHeaderButton.Visibility = visible && canvasLibraries.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        LibrarySelectHeaderButton.IsEnabled = !isLibraryActionRunning;
        LibrarySelectHeaderIcon.Glyph = CanvasLibrariesPanel.IsSelecting ? "\uE73E" : "\uE762";
        ToolTipService.SetToolTip(LibrarySelectHeaderButton, CanvasLibrariesPanel.IsSelecting ? "Done selecting" : "Select library items");
        LibraryRemoveSelectionHeaderButton.Visibility = visible && CanvasLibrariesPanel.IsSelecting ? Visibility.Visible : Visibility.Collapsed;
        LibraryRemoveSelectionHeaderButton.IsEnabled = !isLibraryActionRunning && CanvasLibrariesPanel.SelectedItems.Count > 0;
        LibraryOptionsHeaderButton.IsEnabled = !isLibraryActionRunning && areCanvasLibrariesValid;
    }

    private void LibrarySelectHeaderButton_Click(object sender, RoutedEventArgs e) => CanvasLibrariesPanel.ToggleSelection();
    private void LibraryRemoveSelectionHeaderButton_Click(object sender, RoutedEventArgs e) =>
        _ = RunLibraryActionAsync(() => RemoveLibraryItemsAsync(CanvasLibrariesPanel.SelectedItems));

    private void LibraryOptionsHeaderButton_Click(object sender, RoutedEventArgs e)
    {
        MenuFlyout menu = new();
        if (CanvasLibrariesPanel.IsSelecting && canvasLibraries.Count > 1)
        {
            MenuFlyoutSubItem move = new() { Text = "Move selected items to" };
            foreach (CanvasLibrary library in canvasLibraries)
                move.Items.Add(LibraryMenuItem(library.Name, "\uE8B7", () => MoveLibraryItemsAsync(CanvasLibrariesPanel.SelectedItems, library.Id)));
            move.IsEnabled = CanvasLibrariesPanel.SelectedItems.Count > 0;
            menu.Items.Add(move);
            menu.Items.Add(new MenuFlyoutSeparator());
        }
        menu.Items.Add(LibraryMenuItem("Import from file", "\uE8B5", PickCanvasLibraryFilesAsync));
        menu.Items.Add(LibraryMenuItem("Import library", "\uE896", BrowseCanvasLibrariesAsync));
        menu.Items.Add(LibraryMenuItem("Export all", "\uE898", ExportAllCanvasLibrariesAsync, canvasLibraries.Count > 0));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(LibraryMenuItem("Browse Excalidraw libraries", "\uE71B", BrowseCanvasLibrariesAsync));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(LibraryMenuItem("Remove all", "\uE74D", RemoveAllCanvasLibrariesAsync, canvasLibraries.Count > 0));
        menu.ShowAt(LibraryOptionsHeaderButton);
    }

    private MenuFlyoutItem LibraryMenuItem(string text, string glyph, Func<Task> action, bool enabled = true)
    {
        MenuFlyoutItem item = MenuItem(text, glyph, () => _ = RunLibraryActionAsync(action));
        item.IsEnabled = enabled;
        return item;
    }

    private MenuFlyout CreateCanvasLibraryItemMenu(CanvasLibraryItemReference reference)
    {
        MenuFlyout menu = new();
        menu.Items.Add(LibraryMenuItem("Edit name", "\uE70F", async () =>
        {
            string? name = await ShowNameDialogAsync("Edit library item", "Name", reference.Item.Name, "Save");
            if (name is null) return;
            JsonObject item = JsonNode.Parse(reference.Item.Root.GetRawText())!.AsObject();
            item["name"] = name;
            var updated = reference.Collection with { Document = reference.Collection.Document.WithItems(
                reference.Collection.Document.Items.Select(current => current.Id == reference.Item.Id ? JsonSerializer.SerializeToElement(item) : current.Root)) };
            await CommitCanvasLibrariesAsync(canvasLibraries.Select(library => library.Id == updated.Id ? updated : library).ToArray());
        }));
        menu.Items.Add(LibraryMenuItem("Add to canvas", "\uE710", () => InsertLibraryItemAsync(reference), ViewModel.IsCanvasReady && CurrentInsertContext is not null));
        if (canvasLibraries.Count > 1)
        {
            MenuFlyoutSubItem move = new() { Text = "Move to" };
            foreach (CanvasLibrary library in canvasLibraries.Where(library => library.Id != reference.Collection.Id))
                move.Items.Add(LibraryMenuItem(library.Name, "\uE8B7", () => MoveLibraryItemsAsync([reference], library.Id)));
            menu.Items.Add(move);
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(LibraryMenuItem("Remove item", "\uE74D", () => RemoveLibraryItemsAsync([reference])));
        return menu;
    }

    private MenuFlyout CreateCanvasLibrarySectionMenu(CanvasLibrary reference)
    {
        MenuFlyout menu = new();
        menu.Items.Add(LibraryMenuItem("Rename library", "\uE70F", async () =>
        {
            string? name = await ShowNameDialogAsync("Rename library", "Name", reference.Name, "Rename");
            if (name is null) return;
            await CommitCanvasLibrariesAsync(canvasLibraries.Select(library => library.Id == reference.Id ? library with { Name = name } : library).ToArray());
        }));
        menu.Items.Add(LibraryMenuItem("Export library", "\uE898", () => ExportCanvasLibraryAsync(reference)));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(LibraryMenuItem("Remove library", "\uE74D", async () =>
        {
            if (await ConfirmLibraryRemovalAsync("Remove library?", $"Remove {reference.Name} and its {reference.Document.Items.Count} items? This cannot be undone."))
                await CommitCanvasLibrariesAsync(canvasLibraries.Where(library => library.Id != reference.Id).ToArray());
        }));
        return menu;
    }

    private async Task CommitCanvasLibrariesAsync(IReadOnlyList<CanvasLibrary> value)
    {
        await canvasLibraryStore.SaveAsync(value);
        canvasLibraries = value;
        if (isDisposed) return;
        failedLibraryPreviews.Clear();
        CanvasLibrariesPanel.SetLibraries(value);
        UpdateCanvasLibraryHeader();
    }

    private async Task BrowseCanvasLibrariesAsync()
    {
        LibraryBrowserResult result = await LibraryBrowserDialog.ShowAsync(RootGrid.XamlRoot, RootGrid.ActualTheme);
        if (isDisposed) return;
        if (result.ImportFromFile)
        {
            await PickCanvasLibraryFilesAsync();
        }
        else if (result.LibraryUri is { } uri)
        {
            await ConfirmLibraryImportAsync([], uri);
        }
    }

    private async Task PickCanvasLibraryFilesAsync()
    {
        FileOpenPicker picker = new() { ViewMode = PickerViewMode.List, SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add(".excalidrawlib");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        var files = await picker.PickMultipleFilesAsync();
        if (!isDisposed) await ImportCanvasLibraryFilesAsync(files.Select(file => file.Path).ToArray());
    }

    private async Task ImportCanvasLibraryFilesAsync(IReadOnlyList<string> paths)
    {
        List<CanvasLibrary> imports = [];
        foreach (string path in paths)
        {
            if (new FileInfo(path).Length > ExcalidrawLibraryDocument.MaxFileBytes) throw new InvalidOperationException("Choose a library smaller than 32 MB.");
            imports.Add(new(Guid.NewGuid(), Path.GetFileNameWithoutExtension(path), ExcalidrawLibraryDocument.Parse(await File.ReadAllTextAsync(path))));
        }
        if (imports.Count > 0) await ConfirmLibraryImportAsync(imports);
    }

    private async Task ConfirmLibraryImportAsync(IReadOnlyList<CanvasLibrary> imports, Uri? downloadUri = null)
    {
        if (isDisposed) return;
        string theme = GetEffectiveTheme();
        double dialogWidth = Math.Max(260, Math.Min(780, RootGrid.XamlRoot.Size.Width - 64));
        LibraryImportView content = new(imports, theme)
        {
            Width = dialogWidth - 48,
            Height = Math.Max(160, Math.Min(660, RootGrid.XamlRoot.Size.Height - 96)),
        };
        ContentDialog dialog = new()
        {
            XamlRoot = RootGrid.XamlRoot, RequestedTheme = RootGrid.ActualTheme, Content = content,
            DefaultButton = ContentDialogButton.None,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch,
        };
        dialog.Resources["ContentDialogMaxWidth"] = dialogWidth;
        using CancellationTokenSource importCancellation = new();
        importLibraryCancellation = importCancellation;
        bool accepted = false;
        content.ImportRequested += (_, _) => { accepted = true; dialog.Hide(); };
        content.CancelRequested += (_, _) => { importCancellation.Cancel(); dialog.Hide(); };
        dialog.KeyDown += (_, args) =>
        {
            if (args.Key == Windows.System.VirtualKey.Escape) { args.Handled = true; importCancellation.Cancel(); dialog.Hide(); }
        };
        bool generating = false;
        Task previewsTask = Task.CompletedTask;
        content.PreviewsRequested += (_, _) =>
        {
            if (generating || importCancellation.IsCancellationRequested) return;
            generating = true;
            previewsTask = GenerateImportPreviewsAsync();
        };
        async Task GenerateImportPreviewsAsync()
        {
            try
            {
                while (content.TakePreview() is { } item)
                {
                    importCancellation.Token.ThrowIfCancellationRequested();
                    try { item.CompletePreview(await CreateLibraryItemPreviewAsync(item.Reference, theme, importCancellation.Token)); }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception) { item.CompletePreview(null); }
                }
            }
            catch (OperationCanceledException) { }
            finally { generating = false; }
        }
        bool downloading = false;
        int downloadAttempt = 0;
        Task downloadTask = Task.CompletedTask;
        async Task DownloadAsync()
        {
            if (downloading || downloadUri is null || importCancellation.IsCancellationRequested || isDisposed) return;
            downloading = true;
            int attempt = ++downloadAttempt;
            content.BeginDownload(downloadUri);
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(importCancellation.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            try
            {
                using HttpClient client = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30) };
                Progress<LibraryDownloadProgress> progress = new(value =>
                {
                    if (!isDisposed && !importCancellation.IsCancellationRequested && attempt == downloadAttempt)
                        content.UpdateDownloadProgress(value);
                });
                CanvasLibrary library = await new CanvasLibraryDownloader(client).DownloadAsync(downloadUri, progress, timeout.Token);
                if (!isDisposed && !importCancellation.IsCancellationRequested) content.SetLibraries([library], theme);
            }
            catch (OperationCanceledException) when (importCancellation.IsCancellationRequested) { }
            catch (Exception exception)
            {
                if (!isDisposed && !importCancellation.IsCancellationRequested)
                    content.ShowDownloadError(exception is OperationCanceledException ? "The download timed out. Please retry." : exception.Message);
            }
            finally { downloading = false; }
        }
        if (downloadUri is not null)
        {
            content.BeginDownload(downloadUri);
            dialog.Opened += (_, _) => downloadTask = DownloadAsync();
            content.RetryDownloadRequested += (_, _) => { if (!downloading) downloadTask = DownloadAsync(); };
        }
        dialog.Closed += (_, _) => importCancellation.Cancel();
        try { await dialog.ShowAsync(); }
        finally
        {
            await importCancellation.CancelAsync();
            await downloadTask;
            await previewsTask;
            importLibraryCancellation = null;
        }
        if (!accepted || isDisposed) return;
        var selected = content.SelectedLibraries;
        await CommitCanvasLibrariesAsync(CanvasLibraryStore.Merge(canvasLibraries, selected));
        ViewModel.StatusText = $"Imported {selected.Sum(library => library.Document.Items.Count)} library items";
    }

    private async Task ExportCanvasLibraryAsync(CanvasLibrary library)
    {
        FileSavePicker picker = new() { SuggestedFileName = SafeLibraryFileName(library.Name), SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeChoices.Add("Excalidraw library", [".excalidrawlib"]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        StorageFile? file = await picker.PickSaveFileAsync();
        if (file is not null) { await documentStore.WriteTextAsync(file.Path, library.Document.ToJson()); ViewModel.StatusText = "Library exported"; }
    }

    private async Task ExportAllCanvasLibrariesAsync()
    {
        FolderPicker picker = new() { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        StorageFolder? folder = await picker.PickSingleFolderAsync();
        if (folder is null) return;
        foreach (CanvasLibrary library in canvasLibraries)
        {
            string destination = FindAvailableDestination(folder.Path, SafeLibraryFileName(library.Name) + ".excalidrawlib");
            await documentStore.WriteTextAsync(destination, library.Document.ToJson());
        }
        ViewModel.StatusText = $"Exported {canvasLibraries.Count} libraries";
    }

    private static string SafeLibraryFileName(string name)
    {
        string safe = string.Concat(name.Select(character => Path.GetInvalidFileNameChars().Contains(character) ? '_' : character)).Trim().TrimEnd('.');
        return string.IsNullOrWhiteSpace(safe) ? "Library" : safe;
    }

    private async Task<bool> ConfirmLibraryRemovalAsync(string title, string message)
    {
        ContentDialog dialog = new()
        {
            XamlRoot = RootGrid.XamlRoot, RequestedTheme = RootGrid.ActualTheme, Title = title, Content = message,
            PrimaryButtonText = "Remove", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private async Task RemoveAllCanvasLibrariesAsync()
    {
        if (await ConfirmLibraryRemovalAsync("Remove all library items?", "All saved libraries will be removed. This cannot be undone."))
        { await CommitCanvasLibrariesAsync([]); CanvasLibrariesPanel.EndSelection(); }
    }

    private async Task RemoveLibraryItemsAsync(IReadOnlyList<CanvasLibraryItemReference> selected)
    {
        if (selected.Count == 0 || !await ConfirmLibraryRemovalAsync("Remove library items?", $"Remove {selected.Count} selected items? This cannot be undone.")) return;
        HashSet<string> keys = selected.Select(item => item.Key).ToHashSet(StringComparer.Ordinal);
        await CommitCanvasLibrariesAsync(canvasLibraries.Select(library => library with { Document = library.Document.WithItems(
            library.Document.Items.Where(item => !keys.Contains($"{library.Id:N}:{item.Id}")).Select(item => item.Root)) })
            .Where(library => library.Document.Items.Count > 0).ToArray());
        CanvasLibrariesPanel.EndSelection();
    }

    private async Task MoveLibraryItemsAsync(IReadOnlyList<CanvasLibraryItemReference> selected, Guid targetId)
    {
        CanvasLibrary target = canvasLibraries.Single(library => library.Id == targetId);
        HashSet<string> keys = selected.Where(item => item.Collection.Id != targetId).Select(item => item.Key).ToHashSet(StringComparer.Ordinal);
        HashSet<string> ids = target.Document.Items.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
        var moved = target with { Document = target.Document.WithItems(target.Document.Items.Select(item => item.Root)
            .Concat(selected.Where(item => keys.Contains(item.Key) && ids.Add(item.Item.Id)).Select(item => item.Item.Root))) };
        foreach (var source in selected.Select(item => item.Collection).DistinctBy(library => library.Id))
            if (source.Document.Root.TryGetProperty("files", out var files))
                moved = moved with { Document = moved.Document.WithItems(moved.Document.Items.Select(item => item.Root), files) };
        await CommitCanvasLibrariesAsync(canvasLibraries.Select(library => library.Id == targetId ? moved : library with { Document = library.Document.WithItems(
            library.Document.Items.Where(item => !keys.Contains($"{library.Id:N}:{item.Id}")).Select(item => item.Root)) })
            .Where(library => library.Document.Items.Count > 0).ToArray());
        CanvasLibrariesPanel.EndSelection();
    }

    private async Task InsertLibraryItemAsync(CanvasLibraryItemReference item, JsonObject? position = null, string? expectedContextId = null)
    {
        if (!ViewModel.IsCanvasReady || CurrentInsertContext is not { } contextId) throw new InvalidOperationException("Open a canvas before adding library items.");
        if (expectedContextId is not null && expectedContextId != contextId) throw new InvalidOperationException("The target canvas has changed. Drag the library item again.");
        JsonObject payload = new() { ["kind"] = "libraryItem", ["elements"] = JsonNode.Parse(item.Item.Elements.GetRawText()) };
        if (item.Collection.Document.Root.TryGetProperty("files", out var files)) payload["files"] = JsonNode.Parse(files.GetRawText());
        if (position is not null) payload["position"] = position;
        await InsertContentAsync(contextId, payload);
        ViewModel.StatusText = $"Added {item.Item.Name} to canvas";
    }

    private void CanvasLibraryDropTarget_DragOver(object sender, DragEventArgs args)
    {
        if (!args.DataView.Contains(CanvasLibraryPanel.DragFormat)) return;
        bool canDrop = CanAcceptCanvasLibraryDrop(args);
        args.AcceptedOperation = canDrop ? DataPackageOperation.Copy : DataPackageOperation.None;
        args.DragUIOverride.IsContentVisible = true;
        args.DragUIOverride.Caption = "Add to canvas";
        args.DragUIOverride.IsCaptionVisible = canDrop;
        CanvasLibraryDropTarget.BorderThickness = new Thickness(canDrop ? 1 : 0);
        args.Handled = true;
    }

    private void CanvasLibraryDropTarget_DragLeave(object sender, DragEventArgs args) =>
        CanvasLibraryDropTarget.BorderThickness = new Thickness(0);

    private bool CanAcceptCanvasLibraryDrop(DragEventArgs args)
    {
        if (isDisposed || isLibraryActionRunning || !ViewModel.IsCanvasReady ||
            currentPage != MainPage.Canvas || pendingDocumentLoad is not null ||
            libraryDragContextId is null || libraryDragContextId != CurrentInsertContext ||
            libraryDragItemKey is null || CanvasLibrariesPanel.IsSelecting) return false;
        var point = args.GetPosition(CanvasWebView);
        return double.IsFinite(point.X) && double.IsFinite(point.Y) &&
            point.X >= 0 && point.Y >= 0 && point.X < CanvasWebView.ActualWidth && point.Y < CanvasWebView.ActualHeight;
    }

    private void ClearCanvasLibraryDragState()
    {
        libraryDragContextId = null;
        libraryDragItemKey = null;
        if (isDisposed) return;
        CanvasLibraryDropTarget.Visibility = Visibility.Collapsed;
        CanvasLibraryDropTarget.BorderThickness = new Thickness(0);
    }

    private async void CanvasLibraryDropTarget_Drop(object sender, DragEventArgs args)
    {
        if (!args.DataView.Contains(CanvasLibraryPanel.DragFormat)) return;
        args.Handled = true;
        args.AcceptedOperation = DataPackageOperation.None;
        if (!CanAcceptCanvasLibraryDrop(args)) { ClearCanvasLibraryDragState(); return; }
        var deferral = args.GetDeferral();
        try
        {
            string contextId = libraryDragContextId!;
            string itemKey = libraryDragItemKey!;
            var point = args.GetPosition(CanvasWebView);
            string? key = await args.DataView.GetDataAsync(CanvasLibraryPanel.DragFormat) as string;
            if (key != itemKey || !CanAcceptCanvasLibraryDrop(args)) return;
            CanvasLibraryItemReference? item = CanvasLibrariesPanel.Items.FirstOrDefault(item => item.Key == key);
            CanvasLibraryDropTarget.Visibility = Visibility.Collapsed;
            if (item is null) return;
            bool inserted = false;
            await RunLibraryActionAsync(async () =>
            {
                await InsertLibraryItemAsync(item, new JsonObject { ["x"] = point.X, ["y"] = point.Y }, contextId);
                inserted = true;
            });
            if (inserted) args.AcceptedOperation = DataPackageOperation.Copy;
        }
        catch (Exception exception) { if (!isDisposed) CanvasLibrariesPanel.ShowError(exception.Message); }
        finally { ClearCanvasLibraryDragState(); deferral.Complete(); }
    }

    private bool HandleLibraryPreviewReply(BridgeMessage message)
    {
        if (message.CorrelationId is not { } id || !libraryPreviewRequests.TryGetValue(id, out var completion)) return false;
        if (message.EventName == BridgeEvents.BridgeError) completion.TrySetException(new InvalidOperationException(message.Payload.GetProperty("message").GetString()));
        else if (message.EventName == BridgeEvents.DocumentPreview) completion.TrySetResult(message.Payload);
        else return false;
        return true;
    }

    private void QueueLibraryPreviews()
    {
        if (isDisposed || isGeneratingLibraryPreviews || !ViewModel.IsCanvasReady || canvasHost is null ||
            !TrailingSidebarSplitView.IsPaneOpen || activeTrailingSidebarTab != TrailingSidebarTab.Library) return;
        if (CanvasLibrariesPanel.MissingPreviews.Any(item => !failedLibraryPreviews.Contains(item.Key)))
            _ = GenerateLibraryPreviewsAsync(libraryPreviewCancellation.Token);
    }

    private async Task GenerateLibraryPreviewsAsync(CancellationToken token)
    {
        isGeneratingLibraryPreviews = true;
        try
        {
            foreach (CanvasLibraryItemReference item in CanvasLibrariesPanel.MissingPreviews.Where(item => !failedLibraryPreviews.Contains(item.Key)))
            {
                token.ThrowIfCancellationRequested();
                if (!TrailingSidebarSplitView.IsPaneOpen || activeTrailingSidebarTab != TrailingSidebarTab.Library) break;
                try
                {
                    BitmapImage image = await CreateLibraryItemPreviewAsync(item, GetEffectiveTheme(), token);
                    CanvasLibrariesPanel.SetPreview(item.Key, image);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception) { failedLibraryPreviews.Add(item.Key); }
            }
        }
        catch (OperationCanceledException) { }
        finally { isGeneratingLibraryPreviews = false; QueueLibraryPreviews(); }
    }

    private async Task<BitmapImage> CreateLibraryItemPreviewAsync(CanvasLibraryItemReference item, string theme, CancellationToken token)
    {
        JsonElement document = JsonSerializer.SerializeToElement(new
        {
            elements = item.Item.Elements,
            files = item.Collection.Document.Root.TryGetProperty("files", out var files) ? files : JsonSerializer.SerializeToElement(new { }),
        });
        return await CreateCanvasDocumentPreviewAsync(document, theme, fitToElements: true, decodeWidth: 160, token);
    }

    private async Task<BitmapImage> CreateCanvasDocumentPreviewAsync(JsonElement document, string theme, bool fitToElements, int decodeWidth, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (isDisposed || canvasHost is null || !ViewModel.IsCanvasReady) throw new InvalidOperationException("The canvas preview renderer is not ready.");
        var message = BridgeMessage.Create(BridgeEvents.RequestPreview, new
        {
            document, theme, fitToElements,
        });
        TaskCompletionSource<JsonElement> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        libraryPreviewRequests.Add(message.MessageId, completion);
        try
        {
            canvasHost.Send(message);
            JsonElement preview = await completion.Task.WaitAsync(TimeSpan.FromSeconds(20), token);
            byte[] bytes = Convert.FromBase64String(preview.GetProperty("blobData").GetString()!);
            using InMemoryRandomAccessStream stream = new();
            using (DataWriter writer = new(stream.GetOutputStreamAt(0)))
            { writer.WriteBytes(bytes); await writer.StoreAsync(); writer.DetachStream(); }
            stream.Seek(0);
            BitmapImage image = new() { DecodePixelWidth = decodeWidth };
            await image.SetSourceAsync(stream);
            token.ThrowIfCancellationRequested();
            return image;
        }
        finally { libraryPreviewRequests.Remove(message.MessageId); }
    }

    private void RefreshLibraryTheme()
    {
        libraryPreviewCancellation.Cancel();
        libraryPreviewCancellation.Dispose();
        libraryPreviewCancellation = new();
        failedLibraryPreviews.Clear();
        CanvasLibrariesPanel.SetTheme(GetEffectiveTheme());
        QueueLibraryPreviews();
    }
}
