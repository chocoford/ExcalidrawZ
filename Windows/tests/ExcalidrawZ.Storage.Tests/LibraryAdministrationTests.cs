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
