using System.Net;
using System.Text;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Storage.Cloud;
using ExcalidrawZ.Storage.Documents;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Storage.Tests;

[TestClass]
public sealed class CloudStorageTests
{
    [TestMethod]
    public async Task WebDavRejectsItemsOutsideConnectedFolder()
    {
        using HttpClient client = new(new Handler(_ => new HttpResponseMessage(HttpStatusCode.MultiStatus) { Content = new StringContent("""
          <d:multistatus xmlns:d="DAV:"><d:response><d:href>https://elsewhere.invalid/stolen</d:href>
          <d:propstat><d:status>HTTP/1.1 200 OK</d:status><d:prop><d:resourcetype/></d:prop></d:propstat></d:response></d:multistatus>
          """) }));
        var provider = new WebDavProvider(client, new Uri("https://dav.invalid/drawings/"), "user", "password");
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => provider.ListAsync(""));
    }

    [TestMethod]
    public async Task WebDavUpdateUsesVersionPreconditionAndReportsConflict()
    {
        using HttpClient client = new(new Handler(request =>
        {
            Assert.AreEqual("\"version1\"", request.Headers.GetValues("If-Match").Single());
            return new HttpResponseMessage(HttpStatusCode.PreconditionFailed);
        }));
        var provider = new WebDavProvider(client, new Uri("https://dav.invalid/drawings/"), "user", "password");
        await Assert.ThrowsExactlyAsync<CloudConflictException>(() => provider.UploadAsync("", "A.excalidraw", [], new("A.excalidraw", "A.excalidraw", false, "\"version1\"")));
    }

    [TestMethod]
    public async Task SyncDownloadsUploadsAndKeepsBothVersionsOnConflict()
    {
        using TestDirectory directory = new();
        string root = Path.Combine(directory.Path, "drawings");
        FakeCloud provider = new(); provider.Set("A.excalidraw", Scene("initial"));
        using CloudWorkspaceSynchronizer sync = new(provider, "root", root, Path.Combine(directory.Path, "state.json"), new AtomicFileDocumentStore());
        Assert.AreEqual(1, (await sync.SyncAsync()).Downloaded);
        await File.WriteAllBytesAsync(Path.Combine(root, "A.excalidraw"), Scene("local"));
        Assert.AreEqual(1, (await sync.SyncAsync()).Uploaded);
        await File.WriteAllBytesAsync(Path.Combine(root, "A.excalidraw"), Scene("local again")); provider.Set("A.excalidraw", Scene("remote"));
        var conflict = await sync.SyncAsync();
        Assert.HasCount(1, conflict.Conflicts);
        StringAssert.Contains(await File.ReadAllTextAsync(Path.Combine(root, conflict.Conflicts[0])), "local again");
        StringAssert.Contains(await File.ReadAllTextAsync(Path.Combine(root, "A.excalidraw")), "local again");
        Assert.AreEqual(0, (await sync.SyncAsync()).Downloaded);
        Assert.AreEqual(0, (await sync.SyncAsync()).Uploaded);
        var pending = (await sync.ListConflictsAsync()).Single();
        var snapshot = await sync.PrepareConflictAsync(pending.Id);
        StringAssert.Contains(Encoding.UTF8.GetString(snapshot.Remote!), "remote");
        provider.Set("A.excalidraw", Scene("newer remote"));
        await Assert.ThrowsExactlyAsync<CloudConflictException>(() => sync.ResolveConflictAsync(snapshot, CloudConflictChoice.Local));
        var refreshed = await sync.PrepareConflictAsync(pending.Id);
        await sync.ResolveConflictAsync(refreshed, CloudConflictChoice.Remote);
        StringAssert.Contains(await File.ReadAllTextAsync(Path.Combine(root, "A.excalidraw")), "newer remote");
        Assert.HasCount(0, await sync.ListConflictsAsync());
        Assert.AreEqual(0, (await sync.SyncAsync()).Uploaded);
    }

    [TestMethod]
    public async Task ReadingAndPreviewingAConflictDoesNotWaitForAnUploadInTheSameFolder()
    {
        using TestDirectory directory = new();
        string root = Path.Combine(directory.Path, "drawings");
        FakeCloud provider = new();
        provider.Set("A.excalidraw", Scene("initial A"));
        provider.Set("B.excalidraw", Scene("initial B"));
        using CloudWorkspaceSynchronizer sync = new(provider, "root", root, Path.Combine(directory.Path, "state.json"), new AtomicFileDocumentStore());
        await sync.SyncAsync();
        await File.WriteAllBytesAsync(Path.Combine(root, "A.excalidraw"), Scene("local A"));
        provider.Set("A.excalidraw", Scene("remote A"));
        await sync.SyncAsync();
        var recordedConflict = (await sync.ListConflictsAsync()).Single();
        await File.WriteAllBytesAsync(Path.Combine(root, "B.excalidraw"), Scene("local B"));

        TaskCompletionSource uploadStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource finishUpload = new(TaskCreationOptions.RunContinuationsAsynchronously);
        provider.BeforeUploadAsync = async (_, token) =>
        {
            uploadStarted.TrySetResult();
            await finishUpload.Task.WaitAsync(token);
        };
        Task<CloudSyncResult> syncInProgress = sync.SyncAsync();
        var timeout = TimeSpan.FromSeconds(5);
        try
        {
            await uploadStarted.Task.WaitAsync(timeout);
            var conflicts = await sync.ListConflictsAsync().WaitAsync(timeout);
            Assert.AreEqual(recordedConflict, conflicts.Single());
            var snapshot = await sync.PrepareConflictAsync(recordedConflict.Id).WaitAsync(timeout);
            CollectionAssert.AreEqual(Scene("local A"), snapshot.Local!);
            CollectionAssert.AreEqual(Scene("remote A"), snapshot.Remote!);
            Assert.IsFalse(syncInProgress.IsCompleted);
        }
        finally
        {
            finishUpload.TrySetResult();
            await syncInProgress;
        }
        Assert.AreEqual(1, (await syncInProgress).Uploaded);
    }

    [TestMethod]
    public async Task RejectedUploadRecordsAConflictAndKeepsSyncingOtherDrawings()
    {
        using TestDirectory directory = new();
        string root = Path.Combine(directory.Path, "drawings");
        string first = Path.Combine(root, "A.excalidraw");
        FakeCloud provider = new();
        provider.Set("A.excalidraw", Scene("initial A"));
        provider.Set("B.excalidraw", Scene("initial B"));
        using CloudWorkspaceSynchronizer sync = new(provider, "root", root, Path.Combine(directory.Path, "state.json"), new AtomicFileDocumentStore());
        await sync.SyncAsync();
        await File.WriteAllBytesAsync(first, Scene("edited A"));
        await File.WriteAllBytesAsync(Path.Combine(root, "B.excalidraw"), Scene("edited B"));
        provider.BeforeUploadAsync = (name, _) =>
        {
            if (name == "A.excalidraw") provider.Set(name, Scene("competing A"));
            return Task.CompletedTask;
        };

        CloudSyncResult result = await sync.SyncAsync();
        Assert.AreEqual("A.excalidraw", result.Conflicts.Single());
        Assert.AreEqual(1, result.Uploaded);
        var pending = (await sync.ListConflictsAsync()).Single();
        var snapshot = await sync.PrepareConflictAsync(pending.Id);
        CollectionAssert.AreEqual(Scene("edited A"), snapshot.Local!);
        CollectionAssert.AreEqual(Scene("competing A"), snapshot.Remote!);
    }

    [TestMethod]
    public async Task ConflictSurvivesRestartAndLocalChoiceRejectsAnEditMadeDuringReview()
    {
        using TestDirectory directory = new(); string root = Path.Combine(directory.Path, "drawings"), state = Path.Combine(directory.Path, "state.json");
        FakeCloud provider = new(); provider.Set("A.excalidraw", Scene("initial"));
        using (CloudWorkspaceSynchronizer first = new(provider, "root", root, state, new AtomicFileDocumentStore()))
        {
            await first.SyncAsync(); await File.WriteAllBytesAsync(Path.Combine(root, "A.excalidraw"), Scene("local")); provider.Set("A.excalidraw", Scene("remote")); await first.SyncAsync();
        }
        using CloudWorkspaceSynchronizer sync = new(provider, "root", root, state, new AtomicFileDocumentStore());
        var pending = (await sync.ListConflictsAsync()).Single(); var snapshot = await sync.PrepareConflictAsync(pending.Id);
        await File.WriteAllBytesAsync(Path.Combine(root, "A.excalidraw"), Scene("edited during review"));
        await Assert.ThrowsExactlyAsync<CloudConflictException>(() => sync.ResolveConflictAsync(snapshot, CloudConflictChoice.Remote));
        await sync.ResolveConflictAsync(await sync.PrepareConflictAsync(pending.Id), CloudConflictChoice.Local);
        StringAssert.Contains(Encoding.UTF8.GetString(await provider.DownloadAsync(new("A.excalidraw", "A.excalidraw", false, null))), "edited during review");
        Assert.HasCount(0, await sync.ListConflictsAsync()); Assert.AreEqual(0, (await sync.SyncAsync()).Downloaded);
    }

    [TestMethod]
    public async Task ChoosingRemoteDeletionDoesNotResurrectTheDrawingOnTheNextSync()
    {
        using TestDirectory directory = new(); string root = Path.Combine(directory.Path, "drawings"), path = Path.Combine(root, "A.excalidraw");
        FakeCloud provider = new(); provider.Set("A.excalidraw", Scene("initial"));
        using CloudWorkspaceSynchronizer sync = new(provider, "root", root, Path.Combine(directory.Path, "state.json"), new AtomicFileDocumentStore());
        await sync.SyncAsync(); await File.WriteAllBytesAsync(path, Scene("unsynced edit"));
        await provider.DeleteAsync(new("A.excalidraw", "A.excalidraw", false, null)); await sync.SyncAsync();
        var snapshot = await sync.PrepareConflictAsync((await sync.ListConflictsAsync()).Single().Id);
        Assert.IsNull(snapshot.Remote); Assert.IsNotNull(snapshot.Local);
        await sync.ResolveConflictAsync(snapshot, CloudConflictChoice.Remote);
        Assert.IsFalse(File.Exists(path)); Assert.HasCount(0, await sync.ListConflictsAsync());
        Assert.AreEqual(0, (await sync.SyncAsync()).Uploaded); Assert.HasCount(0, await provider.ListAsync("root"));
    }

    [TestMethod]
    public async Task InvalidSelectedDrawingCannotReplaceCloudContentOrDismissConflict()
    {
        using TestDirectory directory = new(); string root = Path.Combine(directory.Path, "drawings"), path = Path.Combine(root, "A.excalidraw");
        FakeCloud provider = new(); provider.Set("A.excalidraw", Scene("initial"));
        using CloudWorkspaceSynchronizer sync = new(provider, "root", root, Path.Combine(directory.Path, "state.json"), new AtomicFileDocumentStore());
        await sync.SyncAsync(); await File.WriteAllBytesAsync(path, Scene("local")); provider.Set("A.excalidraw", Scene("remote")); await sync.SyncAsync();
        await File.WriteAllTextAsync(path, "broken JSON");
        var snapshot = await sync.PrepareConflictAsync((await sync.ListConflictsAsync()).Single().Id);
        await Assert.ThrowsAsync<System.Text.Json.JsonException>(() => sync.ResolveConflictAsync(snapshot, CloudConflictChoice.Local));
        Assert.HasCount(1, await sync.ListConflictsAsync());
        StringAssert.Contains(Encoding.UTF8.GetString(await provider.DownloadAsync(new("A.excalidraw", "A.excalidraw", false, null))), "remote");
        await sync.ResolveConflictAsync(snapshot, CloudConflictChoice.Remote);
        StringAssert.Contains(await File.ReadAllTextAsync(path), "remote");
    }

    [TestMethod]
    public async Task LinkedFolderMonitorReportsBothPathsOfAnExternalRename()
    {
        using TestDirectory directory = new();
        string subfolder = Directory.CreateDirectory(Path.Combine(directory.Path, "nested")).FullName;
        string source = Path.Combine(subfolder, "original.excalidraw"), destination = Path.Combine(subfolder, "renamed.excalidraw");
        await File.WriteAllBytesAsync(source, Scene("original"));
        var changed = new System.Collections.Concurrent.ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
        TaskCompletionSource renamed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using LinkedFolderChangeMonitor monitor = new(directory.Path, paths =>
        {
            foreach (string path in paths) changed.TryAdd(path, 0);
            if (changed.ContainsKey(source) && changed.ContainsKey(destination)) renamed.TrySetResult();
        });
        File.Move(source, destination);
        await renamed.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [TestMethod]
    public async Task OfflineRenameReplaysAfterRestartAndUploadsEditsToTheSameRemoteItem()
    {
        using TestDirectory directory = new();
        string root = Path.Combine(directory.Path, "drawings"), index = Path.Combine(directory.Path, "state.json");
        string original = Path.Combine(root, "A.excalidraw"), renamed = Path.Combine(root, "B.excalidraw");
        FakeCloud provider = new();
        provider.Set("A.excalidraw", Scene("original"));
        using (CloudWorkspaceSynchronizer first = new(provider, "root", root, index, new AtomicFileDocumentStore()))
        {
            await first.SyncAsync();
            await File.WriteAllBytesAsync(original, Scene("modified while offline"));
            await first.MoveLocalAsync(original, renamed);
            Assert.IsFalse(File.Exists(original));
            Assert.AreEqual("A.excalidraw", (await provider.ListAsync("root")).Single().Name);
        }

        using CloudWorkspaceSynchronizer restarted = new(provider, "root", root, index, new AtomicFileDocumentStore());
        var result = await restarted.SyncAsync();
        var remote = (await provider.ListAsync("root")).Single();
        Assert.AreEqual("A.excalidraw", remote.Id);
        Assert.AreEqual("B.excalidraw", remote.Name);
        Assert.AreEqual(1, provider.MoveCalls);
        Assert.AreEqual(0, provider.DeleteCalls);
        Assert.HasCount(0, result.Conflicts);
        StringAssert.Contains(Encoding.UTF8.GetString(await provider.DownloadAsync(remote)), "modified while offline");
        await restarted.SyncAsync();
        Assert.AreEqual(1, provider.MoveCalls);
    }

    [TestMethod]
    public async Task QueuedRenameDoesNotOverwriteAnUnseenRemoteDestination()
    {
        using TestDirectory directory = new();
        string root = Path.Combine(directory.Path, "drawings"), index = Path.Combine(directory.Path, "state.json");
        string original = Path.Combine(root, "A.excalidraw"), renamed = Path.Combine(root, "B.excalidraw");
        FakeCloud provider = new(); provider.Set("A.excalidraw", Scene("source"));
        using CloudWorkspaceSynchronizer sync = new(provider, "root", root, index, new AtomicFileDocumentStore());
        await sync.SyncAsync();
        await sync.MoveLocalAsync(original, renamed);
        provider.Set("B.excalidraw", Scene("someone else's drawing"));
        provider.Set("Unrelated.excalidraw", Scene("independent download"));
        var result = await sync.SyncAsync();
        Assert.IsTrue(result.HasBlockedMoves);
        Assert.IsTrue(File.Exists(Path.Combine(root, "Unrelated.excalidraw")));
        Assert.AreEqual(0, provider.MoveCalls);
        Assert.AreEqual(0, provider.DeleteCalls);
        Assert.HasCount(3, await provider.ListAsync("root"));
        StringAssert.Contains(await File.ReadAllTextAsync(renamed), "source");
    }

    [TestMethod]
    public async Task CorruptSyncIndexIsPreserved()
    {
        using TestDirectory directory = new(); string state = Path.Combine(directory.Path, "state.json");
        await File.WriteAllTextAsync(state, "corrupt");
        using CloudWorkspaceSynchronizer sync = new(new FakeCloud(), "root", Path.Combine(directory.Path, "drawings"), state, new AtomicFileDocumentStore());
        await Assert.ThrowsExactlyAsync<System.Text.Json.JsonException>(() => sync.SyncAsync());
        Assert.AreEqual("corrupt", await File.ReadAllTextAsync(state));
    }

    [TestMethod]
    [DataRow("onedrive", "OneDrive", "OneDrive · Projects", "item", null, "Projects")]
    [DataRow("googledrive", "Google Drive", "Google Drive · Projects", "item", null, "Projects")]
    [DataRow("dropbox", "Dropbox", "Dropbox · Dropbox · Projects", "id:item", null, "Dropbox · Projects")]
    [DataRow("googledrive", "Google Drive", "Google Drive", "item", null, "Google Drive")]
    [DataRow("onedrive", "OneDrive", "OneDrive · Root", "root", null, "OneDrive")]
    [DataRow("webdav", "WebDAV", "WebDAV · Root", "https://example.invalid/dav/", "https://example.invalid/dav/", "WebDAV")]
    [DataRow("webdav", "WebDAV", "WebDAV · Root", "https://example.invalid/dav/Root/", "https://example.invalid/dav/", "Root")]
    public void CloudLocationNameUsesTheFolderNameExceptAtTheProviderRoot(string provider, string providerName,
        string storedName, string rootId, string? serverUrl, string expected)
    {
        CloudConnection connection = new(Guid.NewGuid().ToString("N"), provider, storedName, rootId, serverUrl);
        Assert.AreEqual(expected, connection.GetLocationName(providerName));
    }

    [TestMethod]
    [DataRow(null, true)]
    [DataRow("parent", false)]
    public async Task GoogleDriveFolderReportsWhenItHasNoParent(string? parentId, bool expectedDriveRoot)
    {
        using HttpClient client = new(new Handler(_ => new(HttpStatusCode.OK)
        {
            Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(new
            {
                id = "folder", name = "Drawings", mimeType = GoogleDriveProvider.FolderMimeType,
                parents = parentId is null ? Array.Empty<string>() : new[] { parentId },
            })),
        }));
        GoogleDriveProvider provider = new(client, _ => Task.FromResult("test-access"));
        var (folder, isDriveRoot) = await provider.GetFolderAsync("folder");
        Assert.AreEqual("Drawings", folder.Name);
        Assert.AreEqual(expectedDriveRoot, isDriveRoot);
    }

    [TestMethod]
    public async Task GoogleDriveKeepsCachedDrawingsWhenPickerAccessIsLost()
    {
        using TestDirectory directory = new();
        string root = Path.Combine(directory.Path, "drawings");
        string path = Path.Combine(root, "A.excalidraw");
        byte[] scene = Scene("google drive drawing");
        bool listed = true, trashed = false;
        using HttpClient client = new(new Handler(request =>
        {
            Assert.AreEqual(HttpMethod.Get, request.Method);
            Assert.AreEqual("test-access", request.Headers.Authorization?.Parameter);
            var uri = request.RequestUri!;
            return uri.AbsolutePath switch
            {
                "/drive/v3/files/folder" => Json("""{"id":"folder","name":"Drawings","mimeType":"application/vnd.google-apps.folder"}"""),
                "/drive/v3/files" => Json(listed
                    ? """{"files":[{"id":"drawing","name":"A.excalidraw","mimeType":"application/octet-stream","headRevisionId":"version-1"}]}"""
                    : """{"files":[]}"""),
                "/drive/v3/files/drawing" when uri.Query.Contains("alt=media", StringComparison.Ordinal) =>
                    new(HttpStatusCode.OK) { Content = new ByteArrayContent(scene) },
                "/drive/v3/files/drawing" when uri.Query.Contains("fields=trashed", StringComparison.Ordinal) =>
                    trashed ? Json("""{"trashed":true}""") : new(HttpStatusCode.NotFound),
                _ => throw new AssertFailedException("Unexpected Google Drive request."),
            };
        }));
        GoogleDriveProvider provider = new(client, _ => Task.FromResult("test-access"));
        using CloudWorkspaceSynchronizer sync = new(provider, "folder", root, Path.Combine(directory.Path, "state.json"), new AtomicFileDocumentStore());
        Assert.AreEqual(1, (await sync.SyncAsync()).Downloaded);
        listed = false;
        Assert.AreEqual(0, (await sync.SyncAsync()).Removed);
        CollectionAssert.AreEqual(scene, await File.ReadAllBytesAsync(path));
        trashed = true;
        Assert.AreEqual(1, (await sync.SyncAsync()).Removed);
        Assert.IsFalse(File.Exists(path));

        static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json) };
    }

    [TestMethod]
    public async Task GoogleDriveRejectsAnUpdateWhenTheRemoteRevisionChanged()
    {
        using HttpClient client = new(new Handler(request =>
        {
            Assert.AreEqual(HttpMethod.Get, request.Method);
            Assert.AreEqual("/drive/v3/files/drawing", request.RequestUri!.AbsolutePath);
            return new(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"id":"drawing","name":"A.excalidraw","mimeType":"application/octet-stream","headRevisionId":"version-2"}"""),
            };
        }));
        GoogleDriveProvider provider = new(client, _ => Task.FromResult("test-access"));
        CloudItem original = new("drawing", "A.excalidraw", false, "version-1");
        await Assert.ThrowsExactlyAsync<CloudConflictException>(() => provider.UploadAsync("folder", original.Name, Scene("local edit"), original));
    }

    private static byte[] Scene(string text) => Encoding.UTF8.GetBytes("{\"type\":\"excalidraw\",\"elements\":[],\"appState\":{},\"files\":{},\"note\":\"" + text + "\"}");
    private sealed class FakeCloud : ICloudStorageProvider
    {
        private readonly Dictionary<string, (CloudItem Item, byte[] Data)> files = [];
        public Func<string, CancellationToken, Task>? BeforeUploadAsync { get; set; }
        public int MoveCalls { get; private set; }
        public int DeleteCalls { get; private set; }
        public void Set(string path, byte[] bytes) => files[path] = (new(path, path, false, Guid.NewGuid().ToString()), bytes);
        public Task<IReadOnlyList<CloudItem>> ListAsync(string folderId, CancellationToken token = default) => Task.FromResult<IReadOnlyList<CloudItem>>(files.Values.Select(entry => entry.Item).ToArray());
        public Task<byte[]> DownloadAsync(CloudItem item, CancellationToken token = default) => Task.FromResult(files[item.Id].Data);
        public async Task<CloudItem> UploadAsync(string folderId, string name, byte[] bytes, CloudItem? existing = null, CancellationToken token = default)
        {
            if (BeforeUploadAsync is { } beforeUpload) await beforeUpload(name, token);
            if (existing is null) { Set(name, bytes); return files[name].Item; }
            if (files[existing.Id].Item.Version != existing.Version) throw new CloudConflictException();
            var updated = existing with { Name = name, Version = Guid.NewGuid().ToString() };
            files[existing.Id] = (updated, bytes);
            return updated;
        }
        public Task DeleteAsync(CloudItem item, CancellationToken token = default) { DeleteCalls++; files.Remove(item.Id); return Task.CompletedTask; }
        public Task<CloudItem> CreateFolderAsync(string folderId, string name, CancellationToken token = default) => Task.FromResult(new CloudItem(name, name, true, null));
        public Task<CloudItem> MoveAsync(CloudItem item, string folderId, string name, CancellationToken token = default)
        {
            MoveCalls++;
            var source = files[item.Id];
            if (source.Item.Version != item.Version) throw new CloudConflictException();
            var moved = source.Item with { Name = name, Version = Guid.NewGuid().ToString() };
            files[item.Id] = (moved, source.Data);
            return Task.FromResult(moved);
        }
    }
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(respond(request)); }
    private sealed class TestDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("ExcalidrawZ.Cloud.Tests.").FullName;
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
