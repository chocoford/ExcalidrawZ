using ExcalidrawZ.Storage.Documents;
using Microsoft.UI.Dispatching;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private LibraryBackupSource[] LinkedBackupSources() => LinkedStorageHeader.MenuItems.OfType<Microsoft.UI.Xaml.Controls.NavigationViewItem>()
        .Select(item => item.DataContext).OfType<SidebarLinkedFolderItem>()
        .Select(folder => new LibraryBackupSource(folder.DisplayName, folder.Path)).ToArray();
    private DispatcherQueueTimer? automaticBackupTimer;
    private Task automaticBackupTask = Task.CompletedTask;
    private readonly CancellationTokenSource automaticBackupCancellation = new();
    private bool? appliedAutomaticBackups;

    private void QueueAutomaticBackup()
    {
        if (isDisposed) return;
        bool enabled = preferencesService.Preferences.AutomaticBackups;
        if (automaticBackupTimer is null)
        {
            automaticBackupTimer = DispatcherQueue.CreateTimer(); automaticBackupTimer.Interval = TimeSpan.FromMinutes(10);
            automaticBackupTimer.Tick += (_, _) => { if (automaticBackupTask.IsCompleted) automaticBackupTask = CreateDailyBackupIfDueAsync(); };
        }
        if (enabled) automaticBackupTimer.Start(); else automaticBackupTimer.Stop();
        if (appliedAutomaticBackups == enabled) return;
        appliedAutomaticBackups = enabled;
        if (enabled && automaticBackupTask.IsCompleted) automaticBackupTask = CreateDailyBackupIfDueAsync();
    }
    private async Task CreateDailyBackupIfDueAsync()
    {
        if (isDisposed || File.Exists(Path.Combine(SecurityDirectory, "key-migration", "migration.json")) || !preferencesService.Preferences.AutomaticBackups || CanvasSessions.Any(session => session.Sync.IsDirty) || pendingPresentationConfigurations.Count > 0) return;
        var token = automaticBackupCancellation.Token;
        try
        {
            if (!Directory.EnumerateFiles(libraryRootPath, "*.excalidraw", SearchOption.AllDirectories).Any() && LinkedBackupSources().Length == 0) return;
            using LibraryBackupStore store = new(libraryRootPath, LibraryBackupPath, new AtomicFileDocumentStore(),
                path => presentationStore.ExportEntryAsync(path, token), catalog: libraryCatalog, linkedSources: LinkedBackupSources());
            if ((await store.ListAsync(token)).Any(record => record.CreatedAt.LocalDateTime.Date == DateTime.Today)) return;
            await store.CreateAsync(token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception exception) { if (!isDisposed) ViewModel.StatusText = AppText.Get("AutomaticBackupCouldNotComplete_4de5e85") + exception.Message; }
    }
    private async Task DisposeAutomaticBackupsAsync()
    {
        automaticBackupTimer?.Stop(); await automaticBackupCancellation.CancelAsync(); await automaticBackupTask; automaticBackupCancellation.Dispose();
    }
}
