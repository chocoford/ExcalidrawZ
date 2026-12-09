using System.IO.Compression;
using System.Text.Json;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Storage.Documents;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Storage.Tests;

[TestClass]
public sealed class LibraryAdministrationTests
{
    [TestMethod]
    public async Task LinkedFolderCannotRecursivelyIncludeItsOwnBackupOutput()
    {
        using TestDirectory directory = new(); string linked = Path.Combine(directory.Path, "linked"); Directory.CreateDirectory(linked);
        string backups = Path.Combine(linked, "backups");
        using LibraryBackupStore store = new(Path.Combine(directory.Path, "library"), backups, new AtomicFileDocumentStore(), linkedSources: [new("Linked", linked)]);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => store.CreateAsync());
        Assert.IsFalse(Directory.Exists(backups));
    }

    [TestMethod]
    public async Task BackupIncludesLinkedFilesAndRestoresCopiesAtTheirSource()
    {
        using TestDirectory directory = new();
        string root = Path.Combine(directory.Path, "library"), linked = Path.Combine(directory.Path, "linked");
        Directory.CreateDirectory(root); Directory.CreateDirectory(Path.Combine(linked, "Nested"));
        string source = Path.Combine(linked, "Nested", "notes.txt"); await File.WriteAllTextAsync(source, "original");
        using LibraryBackupStore store = new(root, Path.Combine(directory.Path, "backups"), new AtomicFileDocumentStore(), linkedSources: [new("Linked folder", linked)]);
        var backup = await store.CreateAsync(); var file = backup.Files.Single();
        Assert.AreEqual("Linked folder", file.SourceName); await File.WriteAllTextAsync(source, "changed");
        string restored = await store.RestoreCopyAsync(backup, file.RelativePath);
        Assert.AreEqual("original", await File.ReadAllTextAsync(restored)); Assert.AreEqual("changed", await File.ReadAllTextAsync(source));
        Assert.AreEqual(Path.GetDirectoryName(source), Path.GetDirectoryName(restored));
    }

    [TestMethod]
    public async Task UnavailableLinkedFolderRestoresACopyUnderMyFiles()
    {
        using TestDirectory directory = new();
        string root = Path.Combine(directory.Path, "library"), linked = Path.Combine(directory.Path, "linked");
        string nested = Directory.CreateDirectory(Path.Combine(linked, "Nested")).FullName;
        string drawing = Path.Combine(nested, "Example.excalidraw");
        await File.WriteAllTextAsync(drawing, ExcalidrawDocument.CreateEmpty().ToJson());
        var catalog = new LibraryCatalog(root, Path.Combine(directory.Path, "catalog.db"));
        catalog.Initialize();
        using LibraryBackupStore store = new(root, Path.Combine(directory.Path, "backups"), new AtomicFileDocumentStore(),
            catalog: catalog, linkedSources: [new("Linked", linked)]);
        var backup = await store.CreateAsync();
        Directory.Move(linked, Path.Combine(directory.Path, "moved"));

        string restored = await store.RestoreCopyAsync(backup, backup.Files.Single().RelativePath);

        Assert.IsFalse(Directory.Exists(linked));
        Assert.AreEqual(Path.Combine(root, "Restored Linked", "Nested", "Example (restored).excalidraw"), restored);
        Assert.IsNotNull(catalog.Find(restored));
        Assert.AreEqual(ExcalidrawDocument.CreateEmpty().ToJson(), await File.ReadAllTextAsync(restored));
    }

    [TestMethod]
    public async Task BackupListsOnlyPublishedRecordsAtTheRoot()
    {
        using TestDirectory directory = new();
        string linked = Directory.CreateDirectory(Path.Combine(directory.Path, "linked")).FullName;
        string nestedId = Guid.NewGuid().ToString("N");
        string nested = Directory.CreateDirectory(Path.Combine(linked, nestedId)).FullName;
        await File.WriteAllTextAsync(Path.Combine(nested, "manifest.json"), JsonSerializer.Serialize(new LibraryBackupRecord(nestedId, DateTimeOffset.UtcNow, [])));
        string backups = Path.Combine(directory.Path, "backups");
        using LibraryBackupStore store = new(Path.Combine(directory.Path, "library"), backups, new AtomicFileDocumentStore(), linkedSources: [new("Linked", linked)]);
        var created = await store.CreateAsync();
        string damagedId = Guid.NewGuid().ToString("N");
        var damaged = Directory.CreateDirectory(Path.Combine(backups, damagedId));
        await File.WriteAllTextAsync(Path.Combine(damaged.FullName, "manifest.json"), JsonSerializer.Serialize(new { Id = damagedId, CreatedAt = DateTimeOffset.UtcNow }));

        var listed = (await store.ListAsync()).Single();

        Assert.AreEqual(created.Id, listed.Id);
        StringAssert.EndsWith(listed.Files.Single().RelativePath, "manifest.json");
    }

    [TestMethod]
    public async Task CancelledBackupRemovesItsUnpublishedFilesAndAllowsRetry()
    {
        using TestDirectory directory = new();
        string root = Directory.CreateDirectory(Path.Combine(directory.Path, "library")).FullName;
        await File.WriteAllTextAsync(Path.Combine(root, "A.excalidraw"), "first drawing");
        await File.WriteAllTextAsync(Path.Combine(root, "B.excalidraw"), "second drawing");
        string backups = Path.Combine(directory.Path, "backups");
        using CancellationTokenSource cancellation = new();
        int captured = 0;
        using LibraryBackupStore store = new(root, backups, new AtomicFileDocumentStore(), _ =>
        {
            if (++captured == 2)
            {
                Assert.HasCount(1, Directory.GetFiles(backups, "*.excalidraw", SearchOption.AllDirectories));
                cancellation.Cancel();
            }
            return Task.FromResult<JsonElement?>(null);
        });

        await Assert.ThrowsAsync<OperationCanceledException>(() => store.CreateAsync(cancellation.Token));
        Assert.HasCount(0, Directory.GetDirectories(backups));
        var retried = await store.CreateAsync();
        Assert.HasCount(2, retried.Files);
        Assert.AreEqual(retried.Id, (await store.ListAsync()).Single().Id);
    }

    [TestMethod]
    public void BackupRetentionKeepsRecentDaysMonthlyAndYearlySnapshots()
    {
        DateTime today = new(2026, 11, 15);
        LibraryBackupRecord Record(string id, int year, int month, int day) => new(id, new DateTimeOffset(new DateTime(year, month, day), TimeZoneInfo.Local.GetUtcOffset(new DateTime(year, month, day))), []);
        var keep = LibraryBackupStore.RetainedIds([Record("today", 2026, 11, 15), Record("week", 2026, 11, 8), Record("month", 2026, 10, 30),
            Record("old-month", 2026, 10, 2), Record("year", 2024, 12, 1), Record("old-year", 2024, 3, 1)], today);
        Assert.HasCount(4, keep); Assert.IsTrue(keep.Contains("today") && keep.Contains("week") && keep.Contains("month") && keep.Contains("year"));
    }
    [TestMethod]
    public async Task BackupRestoresVerifiedCopyAndKeepsCurrentDrawing()
    {
        using TestDirectory directory = new();
        string root = Path.Combine(directory.Path, "library"); Directory.CreateDirectory(root);
        string path = Path.Combine(root, "A.excalidraw");
        string original = ExcalidrawDocument.CreateEmpty().ToJson(); await File.WriteAllTextAsync(path, original);
        using LibraryBackupStore store = new(root, Path.Combine(directory.Path, "backups"), new AtomicFileDocumentStore());
        var backup = await store.CreateAsync();
        await File.WriteAllTextAsync(path, "changed");
        string restored = await store.RestoreCopyAsync(backup, "A.excalidraw");
        Assert.AreEqual(original, await File.ReadAllTextAsync(restored));
        Assert.AreEqual("changed", await File.ReadAllTextAsync(path));
        Assert.AreNotEqual(path, restored);
        Assert.HasCount(1, await store.ListAsync());
    }

    [TestMethod]
    public async Task SimultaneousBackupRestoresKeepBothCopies()
    {
        using TestDirectory directory = new();
        string root = Directory.CreateDirectory(Path.Combine(directory.Path, "library")).FullName;
        string path = Path.Combine(root, "A.excalidraw");
        using LibraryBackupStore store = new(root, Path.Combine(directory.Path, "backups"), new AtomicFileDocumentStore());
        await File.WriteAllTextAsync(path, "first snapshot");
        var first = await store.CreateAsync();
        await File.WriteAllTextAsync(path, "second snapshot");
        var second = await store.CreateAsync();
        await File.WriteAllTextAsync(path, "current drawing");

        string[] copies = await Task.WhenAll(store.RestoreCopyAsync(first, "A.excalidraw"), store.RestoreCopyAsync(second, "A.excalidraw"));

        Assert.AreNotEqual(copies[0], copies[1]);
        Assert.AreEqual("first snapshot", await File.ReadAllTextAsync(copies[0]));
        Assert.AreEqual("second snapshot", await File.ReadAllTextAsync(copies[1]));
        Assert.AreEqual("current drawing", await File.ReadAllTextAsync(path));
    }

    [TestMethod]
    public async Task LockingARenamedDrawingProtectsItsBackupsWithoutTouchingAReplacement()
    {
        using TestDirectory directory = new();
        string root = Directory.CreateDirectory(Path.Combine(directory.Path, "library")).FullName;
        var catalog = new LibraryCatalog(root, Path.Combine(directory.Path, "catalog.db"));
        catalog.Initialize();
        string original = Path.Combine(root, "Original.excalidraw"), renamed = Path.Combine(root, "Renamed.excalidraw");
        await File.WriteAllTextAsync(original, "original content");
        Guid id = catalog.RegisterFile(original).Id;
        using LibraryBackupStore store = new(root, Path.Combine(directory.Path, "backups"), new AtomicFileDocumentStore(), catalog: catalog);
        await store.CreateAsync();
        catalog.Move(original, renamed);
        await File.WriteAllTextAsync(original, "separate replacement");
        Guid replacementId = catalog.RegisterFile(original).Id;
        await store.CreateAsync();

        string key = LockedContentEnvelope.GenerateRecoveryKey();
        await store.ProtectDrawingAsync(renamed, key, "managed-drawing");

        var backups = await store.ListAsync();
        Assert.HasCount(2, backups);
        foreach (var backup in backups)
        {
            var entry = backup.Files.Single(file => file.LibraryItemId == id);
            byte[] encrypted = await store.ReadFileAsync(backup, entry.RelativePath);
            Assert.AreEqual("original content", System.Text.Encoding.UTF8.GetString(LockedContentEnvelope.Decrypt(encrypted, key)));
        }
        var withReplacement = backups.Single(backup => backup.Files.Any(file => file.LibraryItemId == replacementId));
        byte[] unaffected = await store.ReadFileAsync(withReplacement, "Original.excalidraw");
        Assert.AreEqual("separate replacement", System.Text.Encoding.UTF8.GetString(unaffected));
    }

    [TestMethod]
    public async Task BackupRestoreAndExportUseThePublishedPresentationMetadata()
    {
        using TestDirectory directory = new();
        string root = Directory.CreateDirectory(Path.Combine(directory.Path, "library")).FullName;
        await File.WriteAllTextAsync(Path.Combine(root, "A.excalidraw"), ExcalidrawDocument.CreateEmpty().ToJson());
        JsonElement? restored = null;
        using LibraryBackupStore store = new(root, Path.Combine(directory.Path, "backups"), new AtomicFileDocumentStore(),
            _ => Task.FromResult<JsonElement?>(JsonSerializer.SerializeToElement(new { notes = "published" })),
            (_, metadata) => { restored = metadata; return Task.CompletedTask; });
        var published = await store.CreateAsync();
        var stale = published with { Files = [published.Files.Single() with { Presentation = JsonSerializer.SerializeToElement(new { notes = "stale" }) }] };

        await store.RestoreCopyAsync(stale, "A.excalidraw");

        Assert.AreEqual("published", restored?.GetProperty("notes").GetString());
        string exported = Path.Combine(directory.Path, "Export.zip");
        await store.ExportAsync(stale, exported);
        using ZipArchive archive = ZipFile.OpenRead(exported);
        using Stream metadata = archive.GetEntry("_ExcalidrawZ/presentation/A.excalidraw.json")!.Open();
        using JsonDocument presentation = await JsonDocument.ParseAsync(metadata);
        Assert.AreEqual("published", presentation.RootElement.GetProperty("notes").GetString());
    }

    [TestMethod]
    public async Task BackupRejectsDamagedContentAndPathTraversal()
    {
        using TestDirectory directory = new();
        string root = Path.Combine(directory.Path, "library"); Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(Path.Combine(root, "A.excalidraw"), ExcalidrawDocument.CreateEmpty().ToJson());
        string backups = Path.Combine(directory.Path, "backups");
        using LibraryBackupStore store = new(root, backups, new AtomicFileDocumentStore());
        var backup = await store.CreateAsync();
        await File.WriteAllTextAsync(Path.Combine(backups, backup.Id, "A.excalidraw"), "corrupt");
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => store.ReadFileAsync(backup, "A.excalidraw"));
        var malicious = backup with { Files = [new("../../outside.excalidraw", 0, "")] };
        await File.WriteAllTextAsync(Path.Combine(backups, backup.Id, "manifest.json"), JsonSerializer.Serialize(malicious));
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => store.ReadFileAsync(malicious, "../../outside.excalidraw"));
    }

    [TestMethod]
    public async Task MediaCleanupKeepsUndoableImageAndDropsOnlyUnreferencedData()
    {
        using TestDirectory directory = new();
        string path = Path.Combine(directory.Path, "A.excalidraw");
        await File.WriteAllTextAsync(path, """
          {"type":"excalidraw","elements":[{"type":"image","fileId":"deleted","isDeleted":true}],
           "files":{"deleted":{"dataURL":"data:image/png;base64,AQID"},"unused":{"dataURL":"data:image/png;base64,BAUG"}}}
          """);
        EmbeddedMediaCatalog catalog = new(directory.Path, new AtomicFileDocumentStore());
        Assert.HasCount(2, (await catalog.ScanAsync()).Items);
        Assert.AreEqual(1, await catalog.CleanUnusedAsync());
        using JsonDocument result = JsonDocument.Parse(await File.ReadAllTextAsync(path));
        Assert.IsTrue(result.RootElement.GetProperty("files").TryGetProperty("deleted", out _));
        Assert.IsFalse(result.RootElement.GetProperty("files").TryGetProperty("unused", out _));
    }

    private sealed class TestDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("ExcalidrawZ.Administration.Tests.").FullName;
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
