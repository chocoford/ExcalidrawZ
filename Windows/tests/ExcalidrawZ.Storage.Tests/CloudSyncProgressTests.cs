using System.Text;
using ExcalidrawZ.Storage.Cloud;
using ExcalidrawZ.Storage.Documents;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Storage.Tests;

[TestClass]
public sealed class CloudSyncProgressTests
{
    private static CloudSyncResult NoChanges => new(0, 0, 0, []);

    [TestMethod]
    public void RoutineRevisionChecksLeaveCompletedStateQuiet()
    {
        CloudSyncStateTracker state = new(); state.Complete(NoChanges);
        Assert.IsFalse(state.Report(new(CloudSyncPhase.Checking)));
        Assert.AreEqual(CloudSyncPhase.Synced, state.Summary.Phase);
        Assert.IsFalse(state.Summary.IsActive);
    }

    [TestMethod]
    public void FolderPendingStateClearsAfterItsLastQueuedFileIsTransferred()
    {
        CloudSyncStateTracker state = new(); state.Complete(NoChanges);
        state.QueueUpload("Folder/Nested/A.excalidraw");
        Assert.AreEqual(CloudSyncPhase.Queued, state.GetStatus("Folder", isFolder: true).Phase);
        state.Report(new(CloudSyncPhase.Checking, "Folder/Nested/A.excalidraw"));
        state.Report(new(CloudSyncPhase.Uploading, "Folder/Nested/A.excalidraw"));
        state.Report(new(CloudSyncPhase.Synced, "Folder/Nested/A.excalidraw")); state.Complete(NoChanges);
        Assert.AreEqual(CloudSyncPhase.Synced, state.GetStatus("Folder", isFolder: true).Phase);
        Assert.IsFalse(state.Report(new(CloudSyncPhase.Checking, "Folder/Nested/A.excalidraw")));
        Assert.IsFalse(state.Report(new(CloudSyncPhase.Synced, "Folder/Nested/A.excalidraw")));
    }

    [TestMethod]
    public void SaveDuringUploadStaysQueuedUntilItsOwnVersionIsTransferred()
    {
        CloudSyncStateTracker state = new(); state.Complete(NoChanges);
        state.QueueUpload("Folder/A.excalidraw");
        state.Report(new(CloudSyncPhase.Checking, "Folder/A.excalidraw"));
        state.Report(new(CloudSyncPhase.Uploading, "Folder/A.excalidraw"));
        state.QueueUpload("Folder/A.excalidraw");
        Assert.AreEqual(CloudSyncPhase.Uploading, state.GetStatus("Folder/A.excalidraw").Phase);
        state.Report(new(CloudSyncPhase.Synced, "Folder/A.excalidraw")); state.Complete(NoChanges);
        Assert.AreEqual(CloudSyncPhase.Queued, state.GetStatus("Folder/A.excalidraw").Phase);
        Assert.AreEqual(CloudSyncPhase.Queued, state.Summary.Phase);
        state.Report(new(CloudSyncPhase.Checking, "Folder/A.excalidraw"));
        state.Report(new(CloudSyncPhase.Uploading, "Folder/A.excalidraw"));
        state.Report(new(CloudSyncPhase.Synced, "Folder/A.excalidraw")); state.Complete(NoChanges);
        Assert.AreEqual(CloudSyncPhase.Synced, state.Summary.Phase);
    }

    [TestMethod]
    public void FolderStatusIncludesDescendantsAndKeepsSiblingPathsSeparate()
    {
        CloudSyncStateTracker state = new(); state.Complete(NoChanges);
        state.Report(new(CloudSyncPhase.Downloading, "A/Child/drawing.excalidraw"));
        Assert.AreEqual(CloudSyncPhase.Downloading, state.GetStatus("a", isFolder: true).Phase);
        Assert.AreEqual(CloudSyncPhase.Synced, state.GetStatus("AB", isFolder: true).Phase);
        state.Report(new(CloudSyncPhase.Conflict, "A/Child/drawing.excalidraw"));
        state.Complete(new(1, 0, 0, ["A/Child/conflict.excalidraw"]));
        Assert.AreEqual(CloudSyncPhase.Conflict, state.GetStatus("A", isFolder: true).Phase);
        Assert.AreEqual(CloudSyncPhase.Conflict, state.Summary.Phase);
    }

    [TestMethod]
    public void OfflineFailureRetainsReasonAndSuccessfulRetryClearsIt()
    {
        CloudSyncStateTracker state = new(); state.Report(new(CloudSyncPhase.Downloading, "drawing.excalidraw"));
        state.Fail("No network connection", offline: true);
        Assert.AreEqual(CloudSyncPhase.Offline, state.GetStatus("drawing.excalidraw").Phase);
        Assert.AreEqual("No network connection", state.Summary.Message);
        state.Report(new(CloudSyncPhase.Checking, "drawing.excalidraw"));
        state.Report(new(CloudSyncPhase.Downloading, "drawing.excalidraw"));
        state.Report(new(CloudSyncPhase.Synced, "drawing.excalidraw")); state.Complete(NoChanges);
        Assert.AreEqual(CloudSyncPhase.Synced, state.GetStatus("drawing.excalidraw").Phase);
        Assert.IsNull(state.Summary.Message);
    }

    [TestMethod]
    public void UnsavedChangesAreQueuedAndFolderMutationDoesNotRemainQueuedForever()
    {
        CloudSyncStateTracker state = new(); state.Report(new(CloudSyncPhase.Synced, "drawing.excalidraw")); state.Complete(NoChanges);
        Assert.AreEqual(CloudSyncPhase.Queued, state.GetStatus("drawing.excalidraw", hasUnsavedChanges: true).Phase);
        state.QueueUpload("New folder", isFolder: true);
        Assert.AreEqual(CloudSyncPhase.Queued, state.GetStatus("New folder", isFolder: true).Phase);
        state.Complete(NoChanges);
        Assert.AreEqual(CloudSyncPhase.Synced, state.GetStatus("New folder", isFolder: true).Phase);
    }

    [TestMethod]
    public async Task DownloadStateIsPublishedBeforeProviderCompletesAndIdlePassHasNoTransfer()
    {
        using TestDirectory directory = new(); CloudTree cloud = new();
        cloud.AddFile("A.excalidraw", Scene("remote")); cloud.BlockDownload = true;
        using CloudWorkspaceSynchronizer sync = CreateSync(directory.Path, cloud);
        ProgressRecorder progress = new();
        Task<CloudSyncResult> running = sync.SyncAsync(progress);
        await cloud.DownloadStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.AreEqual(CloudSyncPhase.Downloading, progress.State.GetStatus("A.excalidraw").Phase);
        Assert.IsFalse(running.IsCompleted);
        cloud.TransferAllowed.TrySetResult();
        var result = await running; progress.State.Complete(result);
        Assert.AreEqual(1, result.Downloaded);
        Assert.AreEqual(CloudSyncPhase.Synced, progress.State.GetStatus("A.excalidraw").Phase);
        progress.Events.Clear();
        await sync.SyncAsync(progress);
        Assert.IsFalse(progress.Events.Any(item => item.Phase is CloudSyncPhase.Uploading or CloudSyncPhase.Downloading or CloudSyncPhase.Processing));
    }

    [TestMethod]
    public async Task LocalChangePublishesUploadUntilProviderAcknowledgesIt()
    {
        using TestDirectory directory = new(); CloudTree cloud = new(); cloud.AddFile("A.excalidraw", Scene("remote"));
        using CloudWorkspaceSynchronizer sync = CreateSync(directory.Path, cloud);
        await sync.SyncAsync();
        await File.WriteAllBytesAsync(Path.Combine(directory.Path, "drawings", "A.excalidraw"), Scene("edited"));
        cloud.BlockUpload = true; ProgressRecorder progress = new();
        Task<CloudSyncResult> running = sync.SyncAsync(progress);
        await cloud.UploadStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.AreEqual(CloudSyncPhase.Uploading, progress.State.GetStatus("A.excalidraw").Phase);
        cloud.TransferAllowed.TrySetResult();
        var result = await running; progress.State.Complete(result);
        Assert.AreEqual(1, result.Uploaded);
        Assert.AreEqual(CloudSyncPhase.Synced, progress.State.GetStatus("A.excalidraw").Phase);
    }

    [TestMethod]
    public async Task FolderOnlyChangesAreReportedEvenWithoutDrawingTransfers()
    {
        using TestDirectory directory = new(); CloudTree cloud = new();
        using CloudWorkspaceSynchronizer sync = CreateSync(directory.Path, cloud);
        await sync.SyncAsync();
        cloud.AddFolder("folder1", "First", "root");
        var added = await sync.SyncAsync();
        Assert.IsTrue(added.FoldersChanged); Assert.AreEqual(0, added.Downloaded);
        Assert.IsTrue(Directory.Exists(Path.Combine(directory.Path, "drawings", "First")));
        Assert.IsFalse((await sync.SyncAsync()).FoldersChanged);
        cloud.AddFolder("folder2", "Nested", "folder1");
        Assert.IsTrue((await sync.SyncAsync()).FoldersChanged);
        Assert.IsTrue(Directory.Exists(Path.Combine(directory.Path, "drawings", "First", "Nested")));
        cloud.Remove("folder2");
        Assert.IsTrue((await sync.SyncAsync()).FoldersChanged);
        Assert.IsFalse(Directory.Exists(Path.Combine(directory.Path, "drawings", "First", "Nested")));
    }

    [TestMethod]
    public async Task ProviderFailureRetainsFailedFileRatherThanReportingSuccess()
    {
        using TestDirectory directory = new(); CloudTree cloud = new() { DownloadFailure = true }; cloud.AddFile("A.excalidraw", Scene("remote"));
        using CloudWorkspaceSynchronizer sync = CreateSync(directory.Path, cloud); ProgressRecorder progress = new();
        await Assert.ThrowsExactlyAsync<IOException>(() => sync.SyncAsync(progress));
        Assert.AreEqual(CloudSyncPhase.Failed, progress.State.GetStatus("A.excalidraw").Phase);
        Assert.IsFalse(progress.Events.Any(item => item.Phase == CloudSyncPhase.Synced));
        StringAssert.Contains(progress.State.Summary.Message!, "Download failed");
    }

    private static CloudWorkspaceSynchronizer CreateSync(string root, ICloudStorageProvider provider)
        => new(provider, "root", Path.Combine(root, "drawings"), Path.Combine(root, "state.json"), new AtomicFileDocumentStore());
    private static byte[] Scene(string label) => Encoding.UTF8.GetBytes("{\"type\":\"excalidraw\",\"elements\":[],\"appState\":{},\"files\":{},\"note\":\"" + label + "\"}");
    private sealed class ProgressRecorder : IProgress<CloudSyncProgress>
    {
        public CloudSyncStateTracker State { get; } = new();
        public List<CloudSyncProgress> Events { get; } = [];
        public void Report(CloudSyncProgress value) { State.Report(value); Events.Add(value); }
    }
    private sealed class CloudTree : ICloudStorageProvider
    {
        private readonly Dictionary<string, (string Parent, CloudItem Item, byte[] Data)> entries = [];
        public bool BlockDownload { get; set; }
        public bool BlockUpload { get; set; }
        public bool DownloadFailure { get; init; }
        public TaskCompletionSource DownloadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource UploadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource TransferAllowed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void AddFolder(string id, string name, string parent) => entries[id] = (parent, new(id, name, true, "v1"), []);
        public void Remove(string id) => entries.Remove(id);
        public void AddFile(string name, byte[] data) => entries[name] = ("root", new(name, name, false, Guid.NewGuid().ToString()), data);
        public Task<IReadOnlyList<CloudItem>> ListAsync(string folderId, CancellationToken token = default)
            => Task.FromResult<IReadOnlyList<CloudItem>>(entries.Values.Where(entry => entry.Parent == folderId).Select(entry => entry.Item).ToArray());
        public async Task<byte[]> DownloadAsync(CloudItem item, CancellationToken token = default)
        {
            DownloadStarted.TrySetResult();
            if (DownloadFailure) throw new IOException("Download failed");
            if (BlockDownload) await TransferAllowed.Task.WaitAsync(token);
            return entries[item.Id].Data;
        }
        public async Task<CloudItem> UploadAsync(string folderId, string name, byte[] bytes, CloudItem? existing = null, CancellationToken token = default)
        {
            UploadStarted.TrySetResult(); if (BlockUpload) await TransferAllowed.Task.WaitAsync(token);
            string id = existing?.Id ?? name; CloudItem item = new(id, name, false, Guid.NewGuid().ToString()); entries[id] = (folderId, item, bytes); return item;
        }
        public Task DeleteAsync(CloudItem item, CancellationToken token = default) { entries.Remove(item.Id); return Task.CompletedTask; }
        public Task<CloudItem> CreateFolderAsync(string folderId, string name, CancellationToken token = default)
        { string id = Guid.NewGuid().ToString(); AddFolder(id, name, folderId); return Task.FromResult(entries[id].Item); }
        public Task<CloudItem> MoveAsync(CloudItem item, string folderId, string name, CancellationToken token = default) => throw new NotSupportedException();
    }
    private sealed class TestDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("ExcalidrawZ.SyncProgress.").FullName;
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
