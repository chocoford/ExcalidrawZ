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
    [DataRow("onedrive", "https://graph.microsoft.com/v1.0/me/drive?$select=id", "id")]
    [DataRow("dropbox", "https://api.dropboxapi.com/2/users/get_current_account", "account_id")]
    public async Task CloudAccountIdentityComesFromTheAuthorizedProvider(string kind, string url, string property)
    {
        using HttpClient client = new(new Handler(request =>
        {
            Assert.AreEqual(url, request.RequestUri!.AbsoluteUri);
            Assert.AreEqual("Bearer", request.Headers.Authorization!.Scheme);
            Assert.AreEqual("fixture-access", request.Headers.Authorization.Parameter);
            Assert.AreEqual(kind == "onedrive" ? HttpMethod.Get : HttpMethod.Post, request.Method);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"{{\"{property}\":\"account-A\"}}") };
        }));
        static Task<string> AccessToken(CancellationToken _) => Task.FromResult("fixture-access");
        string id = kind == "onedrive"
            ? await new OneDriveProvider(client, AccessToken).GetAccountDriveIdAsync()
            : await new DropboxProvider(client, AccessToken).GetAccountIdAsync();
        Assert.AreEqual("account-A", id);
    }

    [TestMethod]
    public async Task DropboxAndGoogleDriveCheckOneDrawingAndRejectADifferentParent()
    {
        using HttpClient http = new(new Handler(request =>
        {
            string body = request.RequestUri!.AbsolutePath switch
            {
                "/2/files/get_metadata" => """
                    {".tag":"file","id":"id:drawing","name":"A.excalidraw","path_lower":"/a.excalidraw","rev":"r2","server_modified":"2026-12-23T10:00:00Z"}
                    """,
                "/drive/v3/files/drawing" => """
                    {"id":"drawing","name":"A.excalidraw","parents":["folder"],"headRevisionId":"r2","modifiedTime":"2026-12-23T10:00:00Z"}
                    """,
                _ => throw new InvalidOperationException("The drawing check requested a folder listing.")
            };
            return new(HttpStatusCode.OK) { Content = new StringContent(body) };
        }));
        static Task<string> AccessToken(CancellationToken _) => Task.FromResult("fixture-access");
        DropboxProvider dropbox = new(http, AccessToken);
        var dropboxDrawing = await dropbox.FindDrawingAsync("root", new("id:drawing", "A.excalidraw", false, "r1"));
        GoogleDriveProvider google = new(http, AccessToken);
        var requestDrawing = new CloudItem("drawing", "A.excalidraw", false, "r1");
        var googleDrawing = await google.FindDrawingAsync("folder", requestDrawing);
        Assert.AreEqual("r2", dropboxDrawing?.Version);
        Assert.AreEqual("r2", googleDrawing?.Version);
        Assert.AreEqual(new DateTime(2026, 12, 23, 10, 0, 0, DateTimeKind.Utc), dropboxDrawing!.ModifiedAtUtc);
        Assert.AreEqual(dropboxDrawing.ModifiedAtUtc, googleDrawing!.ModifiedAtUtc);
        Assert.IsNull(await google.FindDrawingAsync("previous-folder", requestDrawing));
    }

    [TestMethod]
    public async Task WebDavActiveDrawingUsesDepthZeroAndReadsTheModifiedDate()
    {
        const string url = "https://dav.invalid/drawings/A.excalidraw";
        using HttpClient http = new(new Handler(request =>
        {
            Assert.AreEqual(url, request.RequestUri!.AbsoluteUri);
            Assert.AreEqual("PROPFIND", request.Method.Method);
            Assert.AreEqual("0", request.Headers.GetValues("Depth").Single());
            return new(HttpStatusCode.MultiStatus)
            {
                Content = new StringContent("""
                    <d:multistatus xmlns:d="DAV:"><d:response><d:href>/drawings/A.excalidraw</d:href><d:propstat>
                    <d:status>HTTP/1.1 200 OK</d:status><d:prop><d:getetag>"r2"</d:getetag>
                    <d:getlastmodified>Wed, 23 Dec 2026 10:00:00 GMT</d:getlastmodified></d:prop>
                    </d:propstat></d:response></d:multistatus>
                    """),
            };
        }));
        WebDavProvider dav = new(http, new("https://dav.invalid/drawings/"), "fixture", "fixture");
        var updated = await dav.FindDrawingAsync("", new(url, "A.excalidraw", false, "\"r1\""));
        Assert.AreEqual("\"r2\"", updated?.Version);
        Assert.AreEqual(new DateTime(2026, 12, 23, 10, 0, 0, DateTimeKind.Utc), updated!.ModifiedAtUtc);
    }

    [TestMethod]
    public void ReconnectKeepsTheCacheBoundToItsVerifiedAccount()
    {
        var original = new CloudTokens("old", "old-refresh", DateTimeOffset.UnixEpoch, "account-A");
        var candidate = new CloudTokens("new", null, DateTimeOffset.UnixEpoch, "account-B");

        Assert.IsNull(original.AcceptReconnect(candidate));
        Assert.IsNull(original.AcceptReconnect(candidate with { ProviderAccountId = "account-a" }));
        Assert.IsNull((original with { ProviderAccountId = null }).AcceptReconnect(candidate with { ProviderAccountId = null }));
        Assert.AreEqual(candidate with { ProviderAccountId = "account-A", RefreshToken = "old-refresh" },
            original.AcceptReconnect(candidate with { ProviderAccountId = "account-A" }));
    }

    [TestMethod]
    [DataRow("dropbox")]
    [DataRow("onedrive")]
    [DataRow("googledrive")]
    [DataRow("webdav")]
    public async Task DownloadTimeoutCoversAStalledResponseBody(string kind)
    {
        using HttpClient client = new(new Handler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new StalledDownload()),
        })) { Timeout = TimeSpan.FromMilliseconds(100) };
        ICloudStorageProvider provider = kind switch
        {
            "dropbox" => new DropboxProvider(client, _ => Task.FromResult("token")),
            "onedrive" => new OneDriveProvider(client, _ => Task.FromResult("token")),
            "googledrive" => new GoogleDriveProvider(client, _ => Task.FromResult("token")),
            "webdav" => new WebDavProvider(client, new Uri("https://dav.invalid/drawings/"), "user", "password"),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
        using CancellationTokenSource cleanup = new();
        string id = kind == "webdav" ? "https://dav.invalid/drawings/drawing.excalidraw" : "id:item";
        if (kind == "googledrive") id = "test_item1";
        Task<byte[]> download = provider.DownloadAsync(new(id, "drawing.excalidraw", false, null), cleanup.Token);
        try
        {
            Assert.AreSame(download, await Task.WhenAny(download, Task.Delay(TimeSpan.FromSeconds(3))));
            await Assert.ThrowsExactlyAsync<TimeoutException>(() => download);
        }
        finally { await cleanup.CancelAsync(); }
    }

    private sealed class StalledDownload : MemoryStream
    {
        public override Task CopyToAsync(Stream destination, int bufferSize, CancellationToken cancellationToken) =>
            Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }
    }

    [TestMethod]
    public async Task OneDriveResumesItsDeltaCursorAfterRestartAndPreservesAChildMovedOutOfADeletedFolder()
    {
        using TestDirectory directory = new();
        string root = Path.Combine(directory.Path, "drawings"), index = Path.Combine(directory.Path, "state.json");
        const string graph = "https://graph.microsoft.com/v1.0/me/drive/items/linked/delta";
        int initialScans = 0, downloads = 0, cursorReads = 0;
        using HttpClient client = new(new Handler(request =>
        {
            string url = request.RequestUri!.AbsoluteUri;
            if (url.EndsWith("/items/drawing/content", StringComparison.Ordinal))
            {
                downloads++;
                return new(HttpStatusCode.OK) { Content = new ByteArrayContent(Scene("drawing")) };
            }
            if (url == graph)
            {
                initialScans++;
                return initialScans == 1
                    ? Json("""
                        {"value":[{"id":"folder","name":"Folder","folder":{},"parentReference":{"id":"linked"}},
                                  {"id":"drawing","name":"Drawing.excalidraw","file":{},"eTag":"v1","parentReference":{"id":"folder"}}],
                         "@odata.deltaLink":"https://graph.microsoft.com/v1.0/me/drive/items/linked/delta?token=1"}
                        """)
                    : Json("""
                        {"value":[{"id":"drawing","name":"Drawing.excalidraw","file":{},"eTag":"v1","parentReference":{"id":"linked"}}],
                         "@odata.deltaLink":"https://graph.microsoft.com/v1.0/me/drive/items/linked/delta?token=4"}
                        """);
            }
            cursorReads++;
            return url switch
            {
                graph + "?token=1" => Json("""
                    {"value":[{"id":"folder","deleted":{}}],"@odata.nextLink":"https://graph.microsoft.com/v1.0/me/drive/items/linked/delta?token=2"}
                    """),
                graph + "?token=2" => Json("""
                    {"value":[{"id":"drawing","name":"Drawing.excalidraw","file":{},"eTag":"v1","parentReference":{"id":"linked"}}],
                     "@odata.deltaLink":"https://graph.microsoft.com/v1.0/me/drive/items/linked/delta?token=3"}
                    """),
                graph + "?token=3" => new(HttpStatusCode.Gone),
                _ => throw new AssertFailedException($"Unexpected Graph request: {url}"),
            };
        }));
        using (CloudWorkspaceSynchronizer first = NewSync())
        {
            Assert.AreEqual(1, (await first.SyncAsync()).Downloaded);
            Assert.IsTrue(File.Exists(Path.Combine(root, "Folder", "Drawing.excalidraw")));
        }
        using var reopened = NewSync();
        Assert.AreEqual(1, (await reopened.SyncAsync()).Relocations!.Count);
        Assert.IsTrue(File.Exists(Path.Combine(root, "Drawing.excalidraw")));
        Assert.IsFalse(Directory.Exists(Path.Combine(root, "Folder")));
        Assert.AreEqual(1, initialScans);
        Assert.AreEqual(0, (await reopened.SyncAsync()).Removed);
        Assert.AreEqual(2, initialScans);
        Assert.AreEqual(3, cursorReads);
        Assert.AreEqual(1, downloads);

        CloudWorkspaceSynchronizer NewSync() => new(new OneDriveProvider(client, _ => Task.FromResult("test-access")),
            "linked", root, index, new AtomicFileDocumentStore());
        static HttpResponseMessage Json(string content) => new(HttpStatusCode.OK) { Content = new StringContent(content) };
    }

    [TestMethod]
    public async Task DropboxDeltaPreservesStableIdentityAcrossAPathTombstone()
    {
        using TestDirectory directory = new();
        string root = Path.Combine(directory.Path, "drawings"), index = Path.Combine(directory.Path, "state.json");
        int listings = 0, downloads = 0;
        using HttpClient client = new(new Handler(request =>
        {
            switch (request.RequestUri!.AbsolutePath)
            {
                case "/2/files/get_metadata": return Json("""{"path_lower":"/linked"}""");
                case "/2/files/list_folder":
                    listings++;
                    return Json("""
                        {"entries":[{".tag":"file","id":"id:drawing","name":"Before.excalidraw","path_lower":"/linked/before.excalidraw","rev":"v1"}],
                         "cursor":"first","has_more":false}
                        """);
                case "/2/files/list_folder/continue":
                    return Json("""
                        {"entries":[{".tag":"deleted","path_lower":"/linked/before.excalidraw"},
                                    {".tag":"file","id":"id:drawing","name":"After.excalidraw","path_lower":"/linked/after.excalidraw","rev":"v1"}],
                         "cursor":"next","has_more":false}
                        """);
                case "/2/files/download":
                    downloads++;
                    return new(HttpStatusCode.OK) { Content = new ByteArrayContent(Scene("drawing")) };
                default: throw new AssertFailedException($"Unexpected Dropbox request: {request.RequestUri.AbsolutePath}");
            }
        }));
        using (var initial = NewSync()) await initial.SyncAsync();
        using var reopened = NewSync();
        Assert.AreEqual(1, (await reopened.SyncAsync()).Relocations!.Count);
        Assert.IsFalse(File.Exists(Path.Combine(root, "Before.excalidraw")));
        Assert.IsTrue(File.Exists(Path.Combine(root, "After.excalidraw")));
        Assert.AreEqual(1, listings);
        Assert.AreEqual(1, downloads);

        CloudWorkspaceSynchronizer NewSync() => new(new DropboxProvider(client, _ => Task.FromResult("test-access")),
            "id:linked", root, index, new AtomicFileDocumentStore());
        static HttpResponseMessage Json(string content) => new(HttpStatusCode.OK) { Content = new StringContent(content) };
    }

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
    [DataRow("2")]
    [DataRow(null)]
    public async Task DownloadingIdenticalRemoteContentDoesNotRewriteTheCache(string? newVersion)
    {
        using TestDirectory directory = new();
        string root = Path.Combine(directory.Path, "drawings");
        string path = Path.Combine(root, "A.excalidraw");
        byte[] content = Scene("unchanged");
        CloudItem original = new("drawing-id", "A.excalidraw", false, "1");
        FakeCloud provider = new();
        provider.Set(original, content);
        using CloudWorkspaceSynchronizer sync = new(provider, "root", root,
            Path.Combine(directory.Path, "state.json"), new AtomicFileDocumentStore());
        Assert.AreEqual(1, (await sync.SyncAsync()).Downloaded);
        File.SetLastWriteTimeUtc(path, new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        DateTime modified = File.GetLastWriteTimeUtc(path);
        provider.Set(original with { Version = newVersion }, content);

        var result = await sync.SyncAsync();

        Assert.AreEqual(0, result.Downloaded);
        Assert.AreEqual(0, result.Uploaded);
        Assert.HasCount(0, result.Conflicts);
        Assert.AreEqual(modified, File.GetLastWriteTimeUtc(path));
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task SyncDistinguishesAReplacementFromTheSameDrawingAtTheSameRevision(bool edited, bool sameRemoteContent)
    {
        using TestDirectory directory = new();
        string root = Path.Combine(directory.Path, "drawings"), path = Path.Combine(root, "A.excalidraw");
        var original = new CloudItem("original-id", "A.excalidraw", false, "1");
        var replacement = original with { Id = "replacement-id" };
        byte[] originalContent = Scene("initial");
        byte[] replacementContent = sameRemoteContent ? originalContent : Scene("different cloud drawing");
        var provider = new FakeCloud();
        provider.Set(original, originalContent);
        using var sync = new CloudWorkspaceSynchronizer(provider, "root", root, Path.Combine(directory.Path, "state.json"), new AtomicFileDocumentStore());
        await sync.SyncAsync();
        if (edited) await File.WriteAllBytesAsync(path, Scene("offline changes"));
        await provider.DeleteAsync(original);
        provider.Set(replacement, replacementContent);

        var result = await sync.SyncAsync();

        Assert.AreEqual(0, result.Uploaded);
        CollectionAssert.AreEqual(replacementContent, await provider.DownloadAsync(replacement));
        if (edited)
        {
            Assert.AreEqual("A.excalidraw", result.Conflicts.Single());
            CollectionAssert.AreEqual(Scene("offline changes"), await File.ReadAllBytesAsync(path));
            var snapshot = await sync.PrepareConflictAsync((await sync.ListConflictsAsync()).Single().Id);
            Assert.AreEqual(replacement.Id, snapshot.RemoteItem?.Id);
        }
        else
        {
            Assert.AreEqual(1, result.Downloaded);
            Assert.HasCount(0, result.Conflicts);
            CollectionAssert.AreEqual(replacementContent, await File.ReadAllBytesAsync(path));
        }
    }

    [TestMethod]
    public async Task ConflictDuringFirstUploadKeepsLocalContentAndLetsOtherFilesSync()
    {
        using TestDirectory directory = new();
        string root = Directory.CreateDirectory(Path.Combine(directory.Path, "drawings")).FullName;
        string path = Path.Combine(root, "A.excalidraw");
        var provider = new FakeCloud
        {
            BeforeUploadAsync = (name, _) => name == "A.excalidraw"
                ? throw new CloudConflictException() : Task.CompletedTask,
        };
        using var sync = new CloudWorkspaceSynchronizer(provider, "root", root, Path.Combine(directory.Path, "state.json"), new AtomicFileDocumentStore());
        await File.WriteAllBytesAsync(path, Scene("new local drawing"));
        await File.WriteAllBytesAsync(Path.Combine(root, "B.excalidraw"), Scene("independent drawing"));

        var result = await sync.SyncAsync();

        Assert.AreEqual(1, result.Uploaded);
        Assert.AreEqual("A.excalidraw", result.Conflicts.Single());
        Assert.AreEqual("B.excalidraw", (await provider.ListAsync("root")).Single().Name);
        CollectionAssert.AreEqual(Scene("new local drawing"), await File.ReadAllBytesAsync(path));
        Assert.AreEqual("A.excalidraw", (await sync.ListConflictsAsync()).Single().RelativePath);
    }

    [TestMethod]
    public async Task DrawingRemovedDuringCacheScanDoesNotStopOtherUploads()
    {
        using TestDirectory directory = new();
        string root = Directory.CreateDirectory(Path.Combine(directory.Path, "drawings")).FullName;
        string removed = Path.Combine(root, "Removed.excalidraw");
        await File.WriteAllBytesAsync(removed, Scene("removed while scanning"));
        await File.WriteAllBytesAsync(Path.Combine(root, "Retained.excalidraw"), Scene("retained drawing"));
        FakeCloud provider = new();
        using CloudWorkspaceSynchronizer sync = new(provider, "root", root, Path.Combine(directory.Path, "state.json"), new AtomicFileDocumentStore());
        var progress = new InlineProgress(update =>
        {
            if (update.Phase == CloudSyncPhase.Checking && update.RelativePath == "Removed.excalidraw") File.Delete(removed);
        });

        var result = await sync.SyncAsync(progress);

        Assert.AreEqual(1, result.Uploaded);
        Assert.HasCount(0, result.Conflicts);
        Assert.AreEqual("Retained.excalidraw", (await provider.ListAsync("root")).Single().Name);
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
    [DataRow(false)]
    [DataRow(true)]
    public async Task InvalidCachedEditPreservesTheCloudDrawingAndDoesNotBlockOtherUploads(bool relatedEncryptedContent)
    {
        using TestDirectory directory = new();
        string root = Path.Combine(directory.Path, "drawings"), path = Path.Combine(root, "A.excalidraw");
        FakeCloud provider = new();
        provider.Set("A.excalidraw", Scene("existing drawing"));
        using CloudWorkspaceSynchronizer sync = new(provider, "root", root, Path.Combine(directory.Path, "state.json"), new AtomicFileDocumentStore());
        await sync.SyncAsync();
        byte[] invalid = relatedEncryptedContent
            ? ExcalidrawZ.Domain.Documents.LockedContentEnvelope.Encrypt("{}"u8,
                ExcalidrawZ.Domain.Documents.LockedContentEnvelope.GenerateRecoveryKey(), "presentation", "A")
            : "broken JSON"u8.ToArray();
        await File.WriteAllBytesAsync(path, invalid);
        await File.WriteAllBytesAsync(Path.Combine(root, "B.excalidraw"), Scene("independent drawing"));

        var result = await sync.SyncAsync();

        Assert.AreEqual(1, result.Uploaded);
        Assert.AreEqual("A.excalidraw", result.Conflicts.Single());
        var conflict = await sync.PrepareConflictAsync((await sync.ListConflictsAsync()).Single().Id);
        CollectionAssert.AreEqual(invalid, conflict.Local!);
        CollectionAssert.AreEqual(Scene("existing drawing"), conflict.Remote!);
        await sync.ResolveConflictAsync(conflict, CloudConflictChoice.Remote);
        CollectionAssert.AreEqual(Scene("existing drawing"), await File.ReadAllBytesAsync(path));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task RetryingUnacknowledgedUploadsAfterRestartUsesTheLastSubmittedVersion(bool alreadySynced)
    {
        using TestDirectory directory = new();
        string root = Directory.CreateDirectory(Path.Combine(directory.Path, "drawings")).FullName;
        string state = Path.Combine(directory.Path, "state.json"), path = Path.Combine(root, "A.excalidraw");
        FakeCloud provider = new();
        if (alreadySynced)
        {
            provider.Set("A.excalidraw", Scene("baseline"));
            using CloudWorkspaceSynchronizer initial = new(provider, "root", root, state, new AtomicFileDocumentStore());
            await initial.SyncAsync();
        }

        provider.AfterUpload = () => throw new IOException("Connection closed after the provider saved the drawing.");
        string? uploadedId = null;
        foreach (string note in new[] { "first offline edit", "second offline edit" })
        {
            using CloudWorkspaceSynchronizer offline = new(provider, "root", root, state, new AtomicFileDocumentStore());
            await File.WriteAllBytesAsync(path, Scene(note));
            await Assert.ThrowsExactlyAsync<IOException>(() => offline.SyncAsync());
            var item = (await provider.ListAsync("root")).Single();
            uploadedId ??= item.Id;
            Assert.AreEqual(uploadedId, item.Id);
            CollectionAssert.AreEqual(Scene(note), await provider.DownloadAsync(item));
        }

        provider.AfterUpload = null;
        await File.WriteAllBytesAsync(path, Scene("latest local edit"));
        using CloudWorkspaceSynchronizer reconnected = new(provider, "root", root, state, new AtomicFileDocumentStore());
        var result = await reconnected.SyncAsync();
        Assert.AreEqual(1, result.Uploaded);
        Assert.HasCount(0, result.Conflicts);
        var final = (await provider.ListAsync("root")).Single();
        Assert.AreEqual(uploadedId, final.Id);
        CollectionAssert.AreEqual(Scene("latest local edit"), await provider.DownloadAsync(final));
    }

    [TestMethod]
    public async Task LostUploadReplyDoesNotSuppressARealRemoteEdit()
    {
        using TestDirectory directory = new();
        string root = Directory.CreateDirectory(Path.Combine(directory.Path, "drawings")).FullName;
        string state = Path.Combine(directory.Path, "state.json"), path = Path.Combine(root, "A.excalidraw");
        FakeCloud provider = new() { AfterUpload = () => throw new IOException("Lost reply.") };
        await File.WriteAllBytesAsync(path, Scene("unacknowledged edit"));
        using CloudWorkspaceSynchronizer sync = new(provider, "root", root, state, new AtomicFileDocumentStore());
        await Assert.ThrowsExactlyAsync<IOException>(() => sync.SyncAsync());
        var remote = (await provider.ListAsync("root")).Single() with { Version = "other device revision" };
        provider.Set(remote, Scene("remote edit"));
        await File.WriteAllBytesAsync(path, Scene("newer local edit"));

        var result = await sync.SyncAsync();

        Assert.AreEqual("A.excalidraw", result.Conflicts.Single());
        CollectionAssert.AreEqual(Scene("remote edit"), await provider.DownloadAsync(remote));
        CollectionAssert.AreEqual(Scene("newer local edit"), await File.ReadAllBytesAsync(path));
    }

    [TestMethod]
    public async Task AnUnacknowledgedUploadFollowsAStableRemoteIdentityAfterARename()
    {
        using TestDirectory directory = new();
        string root = Path.Combine(directory.Path, "drawings"), source = Path.Combine(root, "A.excalidraw");
        string state = Path.Combine(directory.Path, "state.json");
        FakeCloud provider = new();
        provider.Set(new CloudItem("original-id", "A.excalidraw", false, "v1"), Scene("baseline"));
        using CloudWorkspaceSynchronizer sync = new(provider, "root", root, state, new AtomicFileDocumentStore());
        await sync.SyncAsync();
        await File.WriteAllBytesAsync(source, Scene("first offline edit"));
        provider.AfterUpload = () => throw new IOException("Lost reply.");
        await Assert.ThrowsExactlyAsync<IOException>(() => sync.SyncAsync());

        var original = (await provider.ListAsync("root")).Single();
        await provider.MoveAsync(original, "root", "Renamed.excalidraw");
        await File.WriteAllBytesAsync(source, Scene("latest offline edit"));
        provider.AfterUpload = null;
        var result = await sync.SyncAsync();

        Assert.AreEqual(1, result.Uploaded);
        Assert.HasCount(0, result.Conflicts);
        var renamed = (await provider.ListAsync("root")).Single();
        Assert.AreEqual("original-id", renamed.Id);
        Assert.AreEqual("Renamed.excalidraw", renamed.Name);
        Assert.IsFalse(File.Exists(source));
        CollectionAssert.AreEqual(Scene("latest offline edit"), await provider.DownloadAsync(renamed));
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
    [DataRow(false)]
    [DataRow(true)]
    public async Task ConflictReviewWaitsForTheRemoteRenameBeforeOfferingResolution(bool oldPathReused)
    {
        using TestDirectory directory = new();
        string root = Path.Combine(directory.Path, "drawings"), source = Path.Combine(root, "A.excalidraw");
        string destination = Path.Combine(root, "Renamed.excalidraw");
        FakeCloud provider = new();
        var item = new CloudItem("original", "A.excalidraw", false, "version 1");
        provider.Set(item, Scene("baseline"));
        using CloudWorkspaceSynchronizer sync = new(provider, "root", root, Path.Combine(directory.Path, "state.json"), new AtomicFileDocumentStore());
        await sync.SyncAsync();
        await File.WriteAllBytesAsync(source, Scene("local edit"));
        item = item with { Version = "version 2" };
        provider.Set(item, Scene("remote edit"));
        await sync.SyncAsync();
        var conflict = (await sync.ListConflictsAsync()).Single();
        var originalSnapshot = await sync.PrepareConflictAsync(conflict.Id);

        await provider.MoveAsync(item, "root", "Renamed.excalidraw");
        if (oldPathReused) provider.Set("A.excalidraw", Scene("unrelated drawing"));
        await File.WriteAllBytesAsync(destination, Scene("occupied destination"));
        Assert.IsTrue((await sync.SyncAsync()).HasBlockedMoves);
        await Assert.ThrowsExactlyAsync<CloudConflictException>(() => sync.PrepareConflictAsync(conflict.Id));
        await Assert.ThrowsExactlyAsync<CloudConflictException>(() => sync.ResolveConflictAsync(originalSnapshot, CloudConflictChoice.Remote));
        CollectionAssert.AreEqual(Scene("local edit"), await File.ReadAllBytesAsync(source));
        CollectionAssert.AreEqual(Scene("occupied destination"), await File.ReadAllBytesAsync(destination));

        File.Delete(destination);
        await sync.SyncAsync();
        var moved = await sync.PrepareConflictAsync(conflict.Id);
        Assert.AreEqual("Renamed.excalidraw", moved.Conflict.RelativePath);
        CollectionAssert.AreEqual(Scene("local edit"), moved.Local!);
        CollectionAssert.AreEqual(Scene("remote edit"), moved.Remote!);
    }

    [TestMethod]
    public async Task DamagedIndexStopsConflictResolutionBeforeReplacingTheDrawing()
    {
        using TestDirectory directory = new();
        string root = Path.Combine(directory.Path, "drawings"), path = Path.Combine(root, "A.excalidraw");
        string state = Path.Combine(directory.Path, "state.json");
        FakeCloud provider = new();
        provider.Set("A.excalidraw", Scene("initial"));
        using CloudWorkspaceSynchronizer sync = new(provider, "root", root, state, new AtomicFileDocumentStore());
        await sync.SyncAsync();
        await File.WriteAllBytesAsync(path, Scene("local edit"));
        provider.Set("A.excalidraw", Scene("remote edit"));
        await sync.SyncAsync();
        var snapshot = await sync.PrepareConflictAsync((await sync.ListConflictsAsync()).Single().Id);
        await File.WriteAllTextAsync(state, "{}");

        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => sync.ResolveConflictAsync(snapshot, CloudConflictChoice.Remote));
        CollectionAssert.AreEqual(Scene("local edit"), await File.ReadAllBytesAsync(path));
        Assert.HasCount(1, await sync.ListConflictsAsync());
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
    public async Task QueuedRenameDoesNotRevertAnIndependentRemoteRenameWithTheSameContentRevision()
    {
        using TestDirectory directory = new();
        string root = Path.Combine(directory.Path, "drawings");
        string pendingPath = Path.Combine(root, "Local.excalidraw");
        var item = new CloudItem("stable-id", "A.excalidraw", false, "1");
        var provider = new FakeCloud();
        provider.Set(item, Scene("original"));
        using var sync = new CloudWorkspaceSynchronizer(provider, "root", root, Path.Combine(directory.Path, "state.json"), new AtomicFileDocumentStore());
        await sync.SyncAsync();
        string originalPath = Path.Combine(root, item.Name);
        await File.WriteAllBytesAsync(originalPath, Scene("offline edits"));
        await sync.MoveLocalAsync(originalPath, pendingPath);
        provider.Set(item with { Name = "Remote.excalidraw" }, Scene("original"));

        var result = await sync.SyncAsync();

        Assert.IsTrue(result.HasBlockedMoves);
        Assert.AreEqual(0, provider.MoveCalls);
        Assert.AreEqual("Remote.excalidraw", (await provider.ListAsync("root")).Single().Name);
        CollectionAssert.AreEqual(Scene("offline edits"), await File.ReadAllBytesAsync(pendingPath));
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
    public async Task RemoteDrawingMovePreservesIdentityAndUploadsOfflineEdits()
    {
        using TestDirectory directory = new();
        string root = Path.Combine(directory.Path, "drawings");
        FakeCloud provider = new();
        var folder = await provider.CreateFolderAsync("root", "Other");
        provider.Set("A.excalidraw", Scene("original"));
        using var transitions = new SemaphoreSlim(1);
        using var saves = new SemaphoreSlim(1);
        List<CloudCacheRelocation> notifications = [];
        using var sync = new CloudWorkspaceSynchronizer(provider, "root", root, Path.Combine(directory.Path, "state.json"),
            new AtomicFileDocumentStore(), saves, transitions, relocation =>
            {
                Assert.AreEqual(0, transitions.CurrentCount);
                Assert.AreEqual(0, saves.CurrentCount);
                notifications.Add(relocation);
                return Task.CompletedTask;
            });
        await sync.SyncAsync();
        string original = Path.Combine(root, "A.excalidraw");
        string movedPath = Path.Combine(root, "Other", "B.excalidraw");
        await File.WriteAllBytesAsync(original, Scene("offline edit"));

        var before = (await provider.ListAsync("root")).Single(item => !item.IsFolder);
        await provider.MoveAsync(before, folder.Id, "B.excalidraw");
        var result = await sync.SyncAsync();

        Assert.AreEqual(1, result.Uploaded);
        Assert.HasCount(0, result.Conflicts);
        Assert.HasCount(1, notifications);
        Assert.AreEqual(new CloudCacheRelocation(original, movedPath, IsFolder: false), notifications[0]);
        Assert.IsFalse(File.Exists(original));
        StringAssert.Contains(await File.ReadAllTextAsync(movedPath), "offline edit");
        var after = (await provider.ListAsync(folder.Id)).Single();
        Assert.AreEqual(before.Id, after.Id);
        StringAssert.Contains(Encoding.UTF8.GetString(await provider.DownloadAsync(after)), "offline edit");
        Assert.AreEqual(0, provider.DeleteCalls);
        Assert.AreEqual(1, provider.MoveCalls);
    }

    [TestMethod]
    [DataRow("Renamed")]
    [DataRow("projects")]
    public async Task OfflineFolderRenameReplaysAfterRestartAndKeepsChildIdentities(string name)
    {
        using TestDirectory directory = new();
        string root = Path.Combine(directory.Path, "drawings"), index = Path.Combine(directory.Path, "state.json");
        var provider = new FakeCloud();
        var folder = await provider.CreateFolderAsync("root", "Projects");
        var child = await provider.UploadAsync(folder.Id, "Child.excalidraw", Scene("original"));
        string source = Path.Combine(root, "Projects");
        string destination;
        using (var sync = new CloudWorkspaceSynchronizer(provider, "root", root, index, new AtomicFileDocumentStore()))
        {
            await sync.SyncAsync();
            await File.WriteAllBytesAsync(Path.Combine(source, "Child.excalidraw"), Scene("offline revision"));
            destination = await sync.RenameLocalFolderAsync(source, name);
            Assert.AreEqual(name, Path.GetFileName(Directory.EnumerateDirectories(root).Single()));
            Assert.AreEqual("Projects", (await provider.ListAsync("root")).Single().Name);
        }
        using var restarted = new CloudWorkspaceSynchronizer(provider, "root", root, index, new AtomicFileDocumentStore());
        var result = await restarted.SyncAsync();
        var renamedFolder = (await provider.ListAsync("root")).Single();
        Assert.AreEqual(folder.Id, renamedFolder.Id);
        Assert.AreEqual(name, renamedFolder.Name);
        var after = (await provider.ListAsync(folder.Id)).Single();
        Assert.AreEqual(child.Id, after.Id);
        StringAssert.Contains(await File.ReadAllTextAsync(Path.Combine(destination, "Child.excalidraw")), "offline revision");
        StringAssert.Contains(Encoding.UTF8.GetString(await provider.DownloadAsync(after)), "offline revision");
        Assert.AreEqual(1, result.Uploaded);
        Assert.AreEqual(1, provider.MoveCalls);
        Assert.AreEqual(0, provider.DeleteCalls);
        Assert.HasCount(0, (await restarted.SyncAsync()).Relocations!);
    }

    [TestMethod]
    public async Task RemoteFolderRenamePreservesAnUnuploadedDescendant()
    {
        using TestDirectory directory = new();
        string root = Path.Combine(directory.Path, "drawings");
        var provider = new FakeCloud();
        var folder = await provider.CreateFolderAsync("root", "Projects");
        var nested = await provider.CreateFolderAsync(folder.Id, "Nested");
        using var sync = new CloudWorkspaceSynchronizer(provider, "root", root, Path.Combine(directory.Path, "state.json"), new AtomicFileDocumentStore());
        await sync.SyncAsync();
        string local = Path.Combine(root, "Projects", "Nested", "Offline.excalidraw");
        await File.WriteAllBytesAsync(local, Scene("unuploaded"));
        await provider.MoveAsync(folder, "root", "Renamed");

        var result = await sync.SyncAsync();
        Assert.AreEqual(1, result.Uploaded);
        Assert.HasCount(1, result.Relocations!);
        Assert.IsTrue(result.Relocations![0].IsFolder);
        Assert.IsFalse(Directory.Exists(Path.Combine(root, "Projects")));
        Assert.IsTrue(File.Exists(Path.Combine(root, "Renamed", "Nested", "Offline.excalidraw")));
        Assert.AreEqual("Offline.excalidraw", (await provider.ListAsync(nested.Id)).Single().Name);
        Assert.AreEqual(0, provider.DeleteCalls);
    }

    [TestMethod]
    public async Task WebDavRenameKeepsTheNewLocationWhenTheFirstReadAfterMoveFails()
    {
        using TestDirectory directory = new();
        string root = Path.Combine(directory.Path, "drawings"), index = Path.Combine(directory.Path, "state.json");
        const string server = "https://example.invalid/dav/";
        string remoteName = "A.excalidraw";
        byte[] remoteContent = Scene("baseline");
        bool failNextRead = false;
        int moves = 0, uploads = 0;
        using var http = new HttpClient(new Handler(request =>
        {
            switch (request.Method.Method)
            {
                case "PROPFIND":
                    return new(HttpStatusCode.MultiStatus) { Content = new StringContent($"""
                        <d:multistatus xmlns:d="DAV:"><d:response><d:href>/dav/{remoteName}</d:href><d:propstat>
                        <d:prop><d:resourcetype/><d:getetag>"version"</d:getetag></d:prop><d:status>HTTP/1.1 200 OK</d:status>
                        </d:propstat></d:response></d:multistatus>
                        """) };
                case "MOVE":
                    moves++;
                    remoteName = new Uri(request.Headers.GetValues("Destination").Single()).Segments[^1];
                    failNextRead = true;
                    return new(HttpStatusCode.NoContent);
                case "GET":
                    if (!failNextRead) return new(HttpStatusCode.OK) { Content = new ByteArrayContent(remoteContent) };
                    failNextRead = false;
                    throw new HttpRequestException("Connection dropped after MOVE completed.");
                case "PUT":
                    uploads++;
                    remoteContent = request.Content!.ReadAsByteArrayAsync().GetAwaiter().GetResult();
                    return new(HttpStatusCode.NoContent);
                default: throw new InvalidOperationException(request.Method.Method);
            }
        }));
        var provider = new WebDavProvider(http, new Uri(server), "test", "test");
        string destination = Path.Combine(root, "Renamed.excalidraw");
        using (var sync = new CloudWorkspaceSynchronizer(provider, server, root, index, new AtomicFileDocumentStore()))
        {
            await sync.SyncAsync();
            string source = Path.Combine(root, remoteName);
            await File.WriteAllBytesAsync(source, Scene("offline edit"));
            await sync.MoveLocalAsync(source, destination);
            await Assert.ThrowsExactlyAsync<HttpRequestException>(() => sync.SyncAsync());
        }

        using var restarted = new CloudWorkspaceSynchronizer(provider, server, root, index, new AtomicFileDocumentStore());
        var result = await restarted.SyncAsync();
        Assert.IsFalse(result.HasBlockedMoves);
        Assert.AreEqual(1, result.Uploaded);
        Assert.AreEqual(1, moves);
        Assert.AreEqual(1, uploads);
        Assert.AreEqual("Renamed.excalidraw", remoteName);
        CollectionAssert.AreEqual(Scene("offline edit"), remoteContent);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    public async Task BlockedFolderRenameNeverUploadsItsStagingDirectory(bool destinationIsFile, bool originalSpelling)
    {
        using TestDirectory directory = new();
        string root = Path.Combine(directory.Path, "drawings"), index = Path.Combine(directory.Path, "state.json");
        FakeCloud provider = new();
        var folder = await provider.CreateFolderAsync("root", "Projects");
        var original = await provider.UploadAsync(folder.Id, "Child.excalidraw", Scene("original"));
        using (var sync = new CloudWorkspaceSynchronizer(provider, "root", root, index, new AtomicFileDocumentStore()))
            await sync.SyncAsync();

        // Interrupt a case-only rename after moving its bytes to staging. A separate
        // directory then takes the intended destination before sync resumes the move.
        Guid stagingId = Guid.NewGuid();
        string staging = Path.Combine(root, $".edz-move-{stagingId:N}");
        Directory.Move(Path.Combine(root, "Projects"), staging);
        await File.WriteAllBytesAsync(Path.Combine(staging, "Child.excalidraw"), Scene("offline edit"));
        string destination = Path.Combine(root, originalSpelling && OperatingSystem.IsWindows() ? "Projects" : "projects");
        if (destinationIsFile) await File.WriteAllTextAsync(destination, "an unrelated file occupies the destination");
        else Directory.CreateDirectory(destination);
        await File.WriteAllBytesAsync(Path.Combine(root, "Independent.excalidraw"), Scene("independent"));
        await File.WriteAllTextAsync(index + ".moves.json", System.Text.Json.JsonSerializer.Serialize(new[]
        {
            new { Source = "Projects", Destination = "projects", Applied = false, IsFolder = true, StagingId = stagingId },
        }));

        using var restarted = new CloudWorkspaceSynchronizer(provider, "root", root, index, new AtomicFileDocumentStore());
        var blocked = await restarted.SyncAsync();
        Assert.IsTrue(blocked.HasBlockedMoves);
        Assert.AreEqual(1, blocked.Uploaded);
        Assert.AreEqual("Projects", (await provider.ListAsync("root")).Single(item => item.IsFolder).Name);
        CollectionAssert.AreEqual(Scene("offline edit"), await File.ReadAllBytesAsync(Path.Combine(staging, "Child.excalidraw")));

        if (destinationIsFile) File.Delete(destination);
        else Directory.Delete(destination);
        var resumed = await restarted.SyncAsync();
        Assert.IsFalse(resumed.HasBlockedMoves);
        Assert.AreEqual(1, resumed.Uploaded);
        Assert.IsFalse(Directory.Exists(staging));
        Assert.AreEqual("projects", (await provider.ListAsync("root")).Single(item => item.IsFolder).Name);
        CollectionAssert.AreEqual(Scene("offline edit"), await provider.DownloadAsync(original));
    }

    [TestMethod]
    public async Task RemoteMoveDoesNotOverwriteAnOccupiedCachePath()
    {
        using TestDirectory directory = new();
        string root = Path.Combine(directory.Path, "drawings");
        var provider = new FakeCloud();
        provider.Set("A.excalidraw", Scene("remote original"));
        using var sync = new CloudWorkspaceSynchronizer(provider, "root", root, Path.Combine(directory.Path, "state.json"), new AtomicFileDocumentStore());
        await sync.SyncAsync();
        string destination = Path.Combine(root, "B.excalidraw");
        await File.WriteAllBytesAsync(destination, Scene("separate offline drawing"));
        await provider.MoveAsync((await provider.ListAsync("root")).Single(), "root", "B.excalidraw");

        Assert.IsTrue((await sync.SyncAsync()).HasBlockedMoves);
        Assert.IsTrue((await sync.SyncAsync()).HasBlockedMoves);
        StringAssert.Contains(await File.ReadAllTextAsync(destination), "separate offline drawing");
        StringAssert.Contains(await File.ReadAllTextAsync(Path.Combine(root, "A.excalidraw")), "remote original");
        Assert.AreEqual(0, provider.DeleteCalls);
        Assert.HasCount(1, await provider.ListAsync("root"));
    }

    [TestMethod]
    public async Task ExistingContentConflictFollowsTheRemoteItemToItsNewPath()
    {
        using TestDirectory directory = new();
        string root = Path.Combine(directory.Path, "drawings");
        var provider = new FakeCloud();
        provider.Set("A.excalidraw", Scene("initial"));
        using var sync = new CloudWorkspaceSynchronizer(provider, "root", root,
            Path.Combine(directory.Path, "state.json"), new AtomicFileDocumentStore());
        await sync.SyncAsync();
        await File.WriteAllBytesAsync(Path.Combine(root, "A.excalidraw"), Scene("local edit"));
        provider.Set("A.excalidraw", Scene("cloud edit"));
        await sync.SyncAsync();
        var conflict = (await sync.ListConflictsAsync()).Single();

        await provider.MoveAsync((await provider.ListAsync("root")).Single(), "root", "Renamed.excalidraw");
        await sync.SyncAsync();
        var relocated = (await sync.ListConflictsAsync()).Single();
        Assert.AreEqual(conflict.Id, relocated.Id);
        Assert.AreEqual("Renamed.excalidraw", relocated.RelativePath);
        var snapshot = await sync.PrepareConflictAsync(relocated.Id);
        StringAssert.Contains(Encoding.UTF8.GetString(snapshot.Local!), "local edit");
        StringAssert.Contains(Encoding.UTF8.GetString(snapshot.Remote!), "cloud edit");
        await sync.ResolveConflictAsync(snapshot, CloudConflictChoice.Remote);
        Assert.IsFalse(File.Exists(Path.Combine(root, "A.excalidraw")));
        StringAssert.Contains(await File.ReadAllTextAsync(Path.Combine(root, "Renamed.excalidraw")), "cloud edit");
    }

    [TestMethod]
    public async Task InterruptedExternalRelocationRecoversTheMovedCache()
    {
        using TestDirectory directory = new();
        string root = Path.Combine(directory.Path, "drawings"), index = Path.Combine(directory.Path, "state.json");
        var provider = new FakeCloud();
        provider.Set("A.excalidraw", Scene("remote original"));
        using (var original = new CloudWorkspaceSynchronizer(provider, "root", root, index, new AtomicFileDocumentStore()))
            await original.SyncAsync();

        string originalPath = Path.Combine(root, "A.excalidraw");
        string destination = Path.Combine(root, "B.excalidraw");
        await File.WriteAllBytesAsync(originalPath, Scene("local edit"));
        await provider.MoveAsync((await provider.ListAsync("root")).Single(), "root", "B.excalidraw");
        await File.WriteAllTextAsync(index + ".relocation.json", """{"Source":"A.excalidraw","Destination":"B.excalidraw"}""");
        File.Move(originalPath, destination);

        using var restarted = new CloudWorkspaceSynchronizer(provider, "root", root, index, new AtomicFileDocumentStore());
        var result = await restarted.SyncAsync();
        Assert.AreEqual(1, result.Uploaded);
        Assert.IsFalse(File.Exists(index + ".relocation.json"));
        StringAssert.Contains(await File.ReadAllTextAsync(destination), "local edit");
        Assert.AreEqual("A.excalidraw", (await provider.ListAsync("root")).Single().Id);
        Assert.AreEqual(0, provider.DeleteCalls);
    }

    [TestMethod]
    public async Task MissingCacheIsRehydratedWithoutDeletingRemoteItems()
    {
        using TestDirectory directory = new();
        string root = Path.Combine(directory.Path, "drawings"), index = Path.Combine(directory.Path, "state.json");
        var provider = new FakeCloud();
        var folder = await provider.CreateFolderAsync("root", "Projects");
        await provider.UploadAsync(folder.Id, "Drawing.excalidraw", Scene("remote drawing"));
        await provider.CreateFolderAsync("root", "Empty");
        using (var original = new CloudWorkspaceSynchronizer(provider, "root", root, index, new AtomicFileDocumentStore()))
            await original.SyncAsync();
        Directory.Move(root, Path.Combine(directory.Path, "previous-cache"));

        using var restarted = new CloudWorkspaceSynchronizer(provider, "root", root, index, new AtomicFileDocumentStore());
        Assert.AreEqual(1, (await restarted.SyncAsync()).Downloaded);
        Assert.AreEqual(0, provider.DeleteCalls);
        Assert.HasCount(2, await provider.ListAsync("root"));
        Assert.IsTrue(Directory.Exists(Path.Combine(root, "Empty")));
        StringAssert.Contains(await File.ReadAllTextAsync(Path.Combine(root, "Projects", "Drawing.excalidraw")), "remote drawing");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ExplicitOfflineDeleteOnlyAppliesToTheVersionTheUserDeleted(bool remoteEdited)
    {
        using TestDirectory directory = new();
        string root = Path.Combine(directory.Path, "drawings"), index = Path.Combine(directory.Path, "state.json");
        string path = Path.Combine(root, "Drawing.excalidraw");
        var provider = new FakeCloud();
        provider.Set("Drawing.excalidraw", Scene("original"));
        using (var original = new CloudWorkspaceSynchronizer(provider, "root", root, index, new AtomicFileDocumentStore()))
        {
            await original.SyncAsync();
            await original.DeleteLocalDrawingAsync(path, File.Delete);
        }
        Assert.IsFalse(File.Exists(path));
        Assert.AreEqual(0, provider.DeleteCalls);
        if (remoteEdited) provider.Set("Drawing.excalidraw", Scene("newer cloud revision"));

        using var restarted = new CloudWorkspaceSynchronizer(provider, "root", root, index, new AtomicFileDocumentStore());
        await restarted.SyncAsync();
        Assert.AreEqual(remoteEdited ? 0 : 1, provider.DeleteCalls);
        Assert.AreEqual(remoteEdited, File.Exists(path));
        if (remoteEdited)
            StringAssert.Contains(await File.ReadAllTextAsync(path), "newer cloud revision");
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
        private readonly Dictionary<string, (CloudItem Item, byte[] Data, string Parent)> files = [];
        public Func<string, CancellationToken, Task>? BeforeUploadAsync { get; set; }
        public Action? AfterUpload { get; set; }
        public int MoveCalls { get; private set; }
        public int DeleteCalls { get; private set; }
        public void Set(string path, byte[] bytes) => Set(new CloudItem(path, path, false, Guid.NewGuid().ToString()), bytes);
        public void Set(CloudItem item, byte[] bytes) => files[item.Id] = (item, bytes, "root");
        public Task<IReadOnlyList<CloudItem>> ListAsync(string folderId, CancellationToken token = default) =>
            Task.FromResult<IReadOnlyList<CloudItem>>(files.Values.Where(entry => entry.Parent == folderId).Select(entry => entry.Item).ToArray());
        public Task<byte[]> DownloadAsync(CloudItem item, CancellationToken token = default) => Task.FromResult(files[item.Id].Data);
        public async Task<CloudItem> UploadAsync(string folderId, string name, byte[] bytes, CloudItem? existing = null, CancellationToken token = default)
        {
            if (BeforeUploadAsync is { } beforeUpload) await beforeUpload(name, token);
            if (existing is null)
            {
                CloudItem item = new(Guid.NewGuid().ToString(), name, false, Guid.NewGuid().ToString());
                files[item.Id] = (item, bytes, folderId);
                AfterUpload?.Invoke();
                return item;
            }
            if (files[existing.Id].Item.Version != existing.Version) throw new CloudConflictException();
            var updated = existing with { Name = name, Version = Guid.NewGuid().ToString() };
            files[existing.Id] = (updated, bytes, folderId);
            AfterUpload?.Invoke();
            return updated;
        }
        public Task DeleteAsync(CloudItem item, CancellationToken token = default) { DeleteCalls++; files.Remove(item.Id); return Task.CompletedTask; }
        public Task<CloudItem> CreateFolderAsync(string folderId, string name, CancellationToken token = default)
        {
            CloudItem item = new(Guid.NewGuid().ToString(), name, true, Guid.NewGuid().ToString());
            files[item.Id] = (item, [], folderId);
            return Task.FromResult(item);
        }
        public Task<CloudItem> MoveAsync(CloudItem item, string folderId, string name, CancellationToken token = default)
        {
            MoveCalls++;
            var source = files[item.Id];
            if (source.Item.Version != item.Version) throw new CloudConflictException();
            var moved = source.Item with { Name = name, Version = Guid.NewGuid().ToString() };
            files[item.Id] = (moved, source.Data, folderId);
            return Task.FromResult(moved);
        }
    }
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(respond(request)); }

    private sealed class InlineProgress(Action<CloudSyncProgress> report) : IProgress<CloudSyncProgress>
    {
        public void Report(CloudSyncProgress value) => report(value);
    }
    private sealed class TestDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("ExcalidrawZ.Cloud.Tests.").FullName;
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
