using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Storage.Documents;
using ExcalidrawZ.Storage.Preferences;
using System.Text.Json;
using System.Security.Cryptography;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;

namespace ExcalidrawZ.App.Views;

/// <summary>Owns library IO; gallery and backup browser own their presentation.</summary>
public sealed class LibraryManagementView : UserControl, IDisposable
{
    private readonly StackPanel body = new() { Spacing = 12 };
    private readonly InfoBar status = new() { IsClosable = false, Visibility = Visibility.Collapsed };
    private readonly ProgressRing progress = new() { Width = 20, Height = 20, IsActive = false, Visibility = Visibility.Collapsed };
    private readonly string category;
    private readonly nint windowHandle;
    private readonly LibraryBackupStore backups;
    private readonly EmbeddedMediaCatalog media;
    private readonly Func<Task<bool>> flush;
    private readonly Func<string, Task> openDrawing;
    private readonly Func<JsonElement, CancellationToken, Task<ImageSource>>? previewDrawing;
    private readonly Func<Task>? libraryChanged;
    private readonly CancellationTokenSource lifetime = new();
    private CancellationTokenSource? previewCancellation;
    private readonly MediaSettingsView? gallery;
    private readonly BackupBrowserView? browser;
    private readonly BackupSettingsView? backupSettings;
    private bool busy, disposed, resourcesDisposed;
    private int pendingPreviews;
    private long previewVersion;
    private (LibraryBackupRecord Record, LibraryBackupFile File)? protectedPreview;
    public Func<byte[], bool?, CancellationToken, Task<byte[]?>>? UnlockBackupPreview { get; set; }

    public LibraryManagementView(string category, string libraryRoot, string backupRoot, nint windowHandle,
        PreferencesService preferences, Func<Task<bool>> flush, Func<string, Task> openDrawing,
        Func<string, Task<JsonElement?>>? capturePresentation = null, Func<string, JsonElement, Task>? restorePresentation = null,
        Func<JsonElement, CancellationToken, Task<ImageSource>>? previewDrawing = null, Func<Task>? libraryChanged = null,
        IReadOnlyList<LibraryBackupSource>? linkedSources = null)
    {
        this.category = category; this.windowHandle = windowHandle; this.flush = flush; this.openDrawing = openDrawing;
        this.previewDrawing = previewDrawing; this.libraryChanged = libraryChanged;
        AtomicFileDocumentStore writer = new();
        backups = new(libraryRoot, backupRoot, writer, capturePresentation, restorePresentation, preferences.Catalog, linkedSources); media = new(libraryRoot, writer);
        Content = body;
        if (category == "media")
        {
            gallery = new(); body.Children.Add(gallery);
            gallery.RefreshRequested += async () => await RunAsync(LoadMediaAsync);
            gallery.CleanupRequested += async () => await RunAsync(CleanMediaAsync);
            gallery.SaveRequested += async item => await RunAsync(() => SaveMediaAsync(item));
            gallery.OpenDrawingRequested += async path => await RunAsync(() => openDrawing(path));
        }
        else if (category == "backups")
        {
            BackupSettingsView settings = new(); backupSettings = settings; browser = settings.Browser;
            browser.PreviewRequested += async (record, file) => await PreviewBackupAsync(record, file);
            browser.RestoreRequested += async (record, file) => await RunAsync(async () =>
            {
                string path = await backups.RestoreCopyAsync(record, file.RelativePath, lifetime.Token);
                if (Path.GetExtension(path).Equals(".excalidraw", StringComparison.OrdinalIgnoreCase)) await openDrawing(path); else ShowStatus(AppText.Get("RestoredCopyTo_28cbac5") + path);
            });
            browser.ExportRequested += async record => await RunAsync(() => ExportBackupAsync(record));
            browser.DeleteRequested += async record => await RunAsync(async () =>
            {
                if (!await ConfirmAsync("Delete backup?", "This backup will be permanently deleted. Your current drawings are kept.", "Delete")) return;
                backups.Delete(record); await LoadBackupsAsync();
            });
        }
        else throw new ArgumentException("Unsupported library management category.", nameof(category));
        if (backupSettings is not null)
        {
            Grid viewport = new() { RowDefinitions = { new() { Height = new(1, GridUnitType.Star) }, new() { Height = GridLength.Auto } } };
            viewport.Children.Add(backupSettings);
            Grid.SetRow(status, 1); status.Margin = new(0, 12, 0, 0); viewport.Children.Add(status);
            Content = viewport;
        }
        else { body.Children.Add(progress); body.Children.Add(status); }
        Loaded += async (_, _) => await RunAsync(category == "media" ? LoadMediaAsync : LoadBackupsAsync);
        Unloaded += (_, _) => Dispose();
    }
    private async Task RunAsync(Func<Task> action)
    {
        if (busy || lifetime.IsCancellationRequested) return;
        busy = true; SetBusy(true); status.Visibility = Visibility.Collapsed;
        try { await action(); }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception exception) { ShowStatus(exception.Message, InfoBarSeverity.Error); }
        finally { busy = false; SetBusy(false); if (disposed && pendingPreviews == 0) DisposeResources(); }
    }
    private void SetBusy(bool value)
    {
        if (backupSettings is not null) { backupSettings.SetBusy(value); return; }
        IsEnabled = !value;
        progress.IsActive = value; progress.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }
    private void ShowStatus(string message, InfoBarSeverity severity = InfoBarSeverity.Informational)
    { if (!lifetime.IsCancellationRequested) { status.Message = message; status.Severity = severity; status.IsOpen = true; status.Visibility = Visibility.Visible; } }
    private async Task LoadMediaAsync()
    {
        EmbeddedMediaScan scan = await media.ScanAsync(lifetime.Token); List<MediaSettingsItem> entries = [];
        foreach (var item in scan.Items)
        {
            lifetime.Token.ThrowIfCancellationRequested(); ImageSource? image = null;
            try
            {
                using InMemoryRandomAccessStream stream = new(); using (DataWriter writer = new(stream.GetOutputStreamAt(0))) { writer.WriteBytes(item.Data); await writer.StoreAsync(); writer.DetachStream(); }
                stream.Seek(0);
                if (item.MimeType == "image/svg+xml") { SvgImageSource source = new(); await source.SetSourceAsync(stream); image = source; }
                else { BitmapImage source = new(); await source.SetSourceAsync(stream); image = source; }
            }
            catch (Exception exception) when (exception is ArgumentException or System.Runtime.InteropServices.COMException) { }
            entries.Add(new(item, image));
        }
        lifetime.Token.ThrowIfCancellationRequested(); gallery!.SetItems(entries);
        if (scan.UnreadableFiles.Count > 0) ShowStatus(AppText.Format("DrawingsCouldNotBeRead_2ce0c3e", scan.UnreadableFiles.Count), InfoBarSeverity.Warning);
    }
    private async Task CleanMediaAsync()
    {
        var scan = await media.ScanAsync(lifetime.Token); int unused = scan.Items.Count(item => item.References.All(reference => !reference.IsUsed));
        if (unused == 0) { ShowStatus(AppText.Get("NoUnusedMediaFound_785846e")); return; }
        if (!await ConfirmAsync("Clean Up Media", $"{unused} unused images can be cleaned up. A backup will be created first. Images referenced by undoable elements are retained; unreadable drawings are skipped.", "Clean Up")) return;
        if (!await flush()) return;
        await backups.CreateAsync(lifetime.Token); int count;
        try { count = await media.CleanUnusedAsync(lifetime.Token); }
        finally { if (libraryChanged is not null) await libraryChanged(); }
        await LoadMediaAsync(); ShowStatus(AppText.Format("RemovedUnusedMediaEntriesA_48822a4", count));
    }
    private async Task SaveMediaAsync(EmbeddedMediaItem item)
    {
        FileSavePicker picker = new() { SuggestedFileName = "Image" };
        picker.FileTypeChoices.Add(item.MimeType, [item.MimeType switch { "image/svg+xml" => ".svg", "image/jpeg" => ".jpg", "image/webp" => ".webp", "image/gif" => ".gif", _ => ".png" }]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, windowHandle);
        if (await picker.PickSaveFileAsync() is { } destination) await FileIO.WriteBytesAsync(destination, item.Data);
    }
    private async Task LoadBackupsAsync()
    { var records = await backups.ListAsync(lifetime.Token); lifetime.Token.ThrowIfCancellationRequested(); browser!.SetBackups(records); }
    private async Task PreviewBackupAsync(LibraryBackupRecord record, LibraryBackupFile file, bool? useRecoveryKey = null)
    {
        previewCancellation?.Cancel(); using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token); previewCancellation = cancellation; pendingPreviews++;
        long version = ++previewVersion; byte[]? clear = null; bool encrypted = false;
        protectedPreview = null;
        try
        {
            if (previewDrawing is null) throw new IOException(AppText.Get("PreviewIsUnavailable_8d864d0"));
            byte[] bytes = await backups.ReadFileAsync(record, file.RelativePath, cancellation.Token);
            encrypted = LockedContentEnvelope.IsLocked(bytes);
            if (encrypted)
            {
                protectedPreview = (record, file);
                clear = UnlockBackupPreview is null ? null : await UnlockBackupPreview(bytes, useRecoveryKey, cancellation.Token);
                cancellation.Token.ThrowIfCancellationRequested();
                if (version != previewVersion) return;
                if (clear is null) { ShowBackupUnlock(record, file); return; }
                bytes = clear;
            }
            using JsonDocument document = JsonDocument.Parse(bytes); var image = await previewDrawing(document.RootElement, cancellation.Token); cancellation.Token.ThrowIfCancellationRequested();
            if (version == previewVersion) browser!.SetPreview(record.Id, file.RelativePath, image);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception exception)
        {
            if (!lifetime.IsCancellationRequested && version == previewVersion)
            { if (encrypted) ShowBackupUnlock(record, file, exception.Message); else browser!.ShowPreviewError(record.Id, file.RelativePath, exception.Message); }
        }
        finally { if (clear is not null) CryptographicOperations.ZeroMemory(clear); if (ReferenceEquals(previewCancellation, cancellation)) previewCancellation = null; pendingPreviews--; if (disposed && !busy && pendingPreviews == 0) DisposeResources(); }
    }
    private void ShowBackupUnlock(LibraryBackupRecord record, LibraryBackupFile file, string? error = null) =>
        browser!.ShowLockedPreview(record.Id, file.RelativePath,
            () => { if (pendingPreviews == 0) _ = PreviewBackupAsync(record, file, false); },
            () => { if (pendingPreviews == 0) _ = PreviewBackupAsync(record, file, true); }, error);
    public void RevokeProtectedPreview()
    {
        if (disposed || protectedPreview is not { } target) return;
        ++previewVersion; previewCancellation?.Cancel(); ShowBackupUnlock(target.Record, target.File);
    }
    private async Task ExportBackupAsync(LibraryBackupRecord record)
    {
        FileSavePicker picker = new() { SuggestedFileName = "ExcalidrawZ backup " + record.CreatedAt.ToLocalTime().ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) };
        picker.FileTypeChoices.Add("ZIP archive", [".zip"]); WinRT.Interop.InitializeWithWindow.Initialize(picker, windowHandle);
        if (await picker.PickSaveFileAsync() is { } destination) await backups.ExportAsync(record, destination.Path, lifetime.Token);
    }
    private async Task<bool> ConfirmAsync(string title, string message, string action)
    {
        ContentDialog dialog = new() { XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Title = title, Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap }, PrimaryButtonText = action, CloseButtonText = AppText.Get("Cancel") };
        DialogButtonRoles.Apply(dialog, destructive: true);
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }
    public void Dispose() { if (disposed) return; disposed = true; lifetime.Cancel(); if (!busy && pendingPreviews == 0) DisposeResources(); }
    private void DisposeResources() { if (resourcesDisposed) return; resourcesDisposed = true; backups.Dispose(); lifetime.Dispose(); }
}
