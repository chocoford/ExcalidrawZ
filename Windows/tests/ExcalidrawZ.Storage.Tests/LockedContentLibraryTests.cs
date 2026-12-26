using System.Security.Cryptography;
using System.Text.Json;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Domain.Presentation;
using ExcalidrawZ.Storage.Documents;
using ExcalidrawZ.Storage.Presentation;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Storage.Tests;

[TestClass]
public sealed class LockedContentLibraryTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    [TestMethod]
    public async Task UnlocksEveryMatchingFileIncludingDeletedGroupsAndKeepsOtherKeysLocked()
    {
        using Fixture fixture = new();
        string firstKey = LockedContentEnvelope.GenerateRecoveryKey(), secondKey = LockedContentEnvelope.GenerateRecoveryKey();
        await fixture.DrawingAsync("default/A.excalidraw", firstKey);
        await fixture.DrawingAsync("default/B.excalidraw", secondKey);
        string deleted = await fixture.DrawingAsync("Group/C.excalidraw", firstKey);
        fixture.Catalog.MoveToTrash(Path.GetDirectoryName(deleted)!);
        await fixture.DrawingAsync("Group/C.excalidraw"); // Reuse the old path with unrelated plaintext.

        var files = await fixture.Library.ListAsync(); Assert.HasCount(3, files);
        Assert.HasCount(1, files.Where(file => file.File.TrashEntryId is not null));
        Assert.AreEqual(2, await fixture.Library.UnlockMatchingAsync(firstKey));
        files = await fixture.Library.ListAsync(); Assert.HasCount(2, files.Where(file => file.IsUnlocked));
        Assert.IsFalse(files.Single(file => file.Name == "B").IsUnlocked);
        await Assert.ThrowsExactlyAsync<CryptographicException>(() => fixture.Library.UnlockMatchingAsync(LockedContentEnvelope.GenerateRecoveryKey()));
        fixture.Documents.RevokeReadAccess();
        Assert.IsTrue((await fixture.Library.ListAsync()).All(file => !file.IsUnlocked));
        using CancellationTokenSource canceled = new(); canceled.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => fixture.Library.UnlockMatchingAsync(firstKey, canceled.Token));
        Assert.IsFalse(fixture.Documents.IsUnlocked(files[0].Path));
    }

    [TestMethod]
    public async Task RemovingLockFromDeletedFileKeepsItsHistoryAndPresentationUsableAfterRestore()
    {
        using Fixture fixture = new(); string key = LockedContentEnvelope.GenerateRecoveryKey();
        string file = await fixture.DrawingAsync("default/A.excalidraw", key);
        var trash = fixture.Catalog.MoveToTrash(file);
        string reused = await fixture.DrawingAsync("default/A.excalidraw");
        byte[] unrelated = await File.ReadAllBytesAsync(reused);
        await fixture.Library.UnlockMatchingAsync(key);
        var locked = (await fixture.Library.ListAsync()).Single();
        await fixture.Documents.RemoveLockAsync(locked.Path, async (id, recovery) =>
        {
            await fixture.History.RemoveProtectionAsync(locked.File.ItemId, recovery);
            await fixture.Presentations.RemoveProtectionAsync(locked.File.ItemId, recovery, id);
        });
        Assert.IsFalse(LockedContentEnvelope.IsLocked(await File.ReadAllBytesAsync(locked.Path)));
        Assert.HasCount(0, await fixture.Library.ListAsync());
        fixture.Documents.RelockAll();
        string restored = fixture.Catalog.RestoreFromTrash(trash.Id);
        var checkpoint = (await fixture.History.LoadAsync(restored)).Single();
        _ = await fixture.History.ReadDocumentAsync(restored, checkpoint);
        Assert.AreEqual(1, (await fixture.Presentations.LoadAsync(PresentationConfigurationStore.FileKey(restored))).Pages.Count);
        CollectionAssert.AreEqual(unrelated, await File.ReadAllBytesAsync(reused));
    }

    [TestMethod]
    public async Task RemovingLockRequiresAnActiveSessionAndDoesNotReplaceCiphertextAfterRevocation()
    {
        using Fixture fixture = new(); string key = LockedContentEnvelope.GenerateRecoveryKey();
        string file = await fixture.DrawingAsync("default/A.excalidraw", key);
        byte[] original = await File.ReadAllBytesAsync(file);
        await Assert.ThrowsExactlyAsync<LockedDocumentException>(() => fixture.Documents.RemoveLockAsync(file, (_, _) => Task.CompletedTask));
        await fixture.Library.UnlockMatchingAsync(key);
        await Assert.ThrowsExactlyAsync<LockedDocumentException>(() => fixture.Documents.RemoveLockAsync(file, (_, _) => { fixture.Documents.RevokeReadAccess(); return Task.CompletedTask; }));
        CollectionAssert.AreEqual(original, await File.ReadAllBytesAsync(file));
    }

    [TestMethod]
    public async Task RemovingOneLockDoesNotRevokeAnAlreadyUnlockedRestoredCopy()
    {
        using Fixture fixture = new(); string key = LockedContentEnvelope.GenerateRecoveryKey();
        string file = await fixture.DrawingAsync("default/A.excalidraw", key);
        string copy = Path.Combine(fixture.Root, "default", "Copy.excalidraw"); File.Copy(file, copy); fixture.Catalog.RegisterFile(copy);
        await fixture.Library.UnlockMatchingAsync(key);
        await fixture.Documents.RemoveLockAsync(file, (_, _) => Task.CompletedTask);
        Assert.IsTrue(fixture.Documents.IsUnlocked(copy));
        _ = await fixture.Documents.ReadAsync(copy);
        fixture.Documents.RelockAll(); Assert.IsFalse(fixture.Documents.IsUnlocked(copy));
    }

    [TestMethod]
    public async Task LostKeyDeletionPreservesPlaintextSiblingsInTrashAndBackupsAndRemovesHistory()
    {
        using Fixture fixture = new(); string key = LockedContentEnvelope.GenerateRecoveryKey();
        string live = await fixture.DrawingAsync("default/A.excalidraw", key);
        string deleted = await fixture.DrawingAsync("Group/B.excalidraw", key);
        await fixture.DrawingAsync("Group/Keep.excalidraw");
        var backup = await fixture.Backups.CreateAsync();
        var trash = fixture.Catalog.MoveToTrash(Path.GetDirectoryName(deleted)!);
        await fixture.DrawingAsync("default/Keep.excalidraw");
        var reviewed = await fixture.Library.ListAsync(); Assert.HasCount(2, reviewed);
        await fixture.Library.DeleteAfterLostKeyAsync(reviewed, fixture.History, fixture.Backups);
        Assert.IsFalse(File.Exists(live)); Assert.HasCount(0, await fixture.Library.ListAsync());
        string restored = fixture.Catalog.RestoreFromTrash(trash.Id);
        Assert.IsTrue(File.Exists(Path.Combine(restored, "Keep.excalidraw")));
        Assert.IsFalse(File.Exists(Path.Combine(restored, "B.excalidraw")));
        var retained = (await fixture.Backups.ListAsync()).Single(record => record.Id == backup.Id);
        Assert.HasCount(1, retained.Files);
        _ = await fixture.Backups.ReadFileAsync(retained, retained.Files.Single().RelativePath);
        Assert.IsTrue(File.Exists(Path.Combine(fixture.Root, "default", "Keep.excalidraw")));
        Assert.IsFalse(Directory.EnumerateFiles(Path.Combine(fixture.DirectoryPath, "history", "snapshots")).Any(path => LockedContentEnvelope.IsLocked(File.ReadAllBytes(path))));
    }

    [TestMethod]
    public async Task LostKeyDeletionRejectsChangedContentsBeforeDeletingAnyFile()
    {
        using Fixture fixture = new(); string key = LockedContentEnvelope.GenerateRecoveryKey();
        string first = await fixture.DrawingAsync("default/A.excalidraw", key);
        var reviewed = await fixture.Library.ListAsync();
        await fixture.DrawingAsync("default/B.excalidraw", key);
        await Assert.ThrowsExactlyAsync<IOException>(() => fixture.Library.DeleteAfterLostKeyAsync(reviewed, fixture.History, fixture.Backups));
        Assert.IsTrue(File.Exists(first)); Assert.HasCount(2, await fixture.Library.ListAsync());
    }

    [TestMethod]
    public async Task LostKeyDeletionRejectsNewBackupsAndCanRetryAnInterruptedBackupCleanup()
    {
        using Fixture fixture = new(); string key = LockedContentEnvelope.GenerateRecoveryKey();
        await fixture.DrawingAsync("default/A.excalidraw", key);
        var reviewed = await fixture.Library.ListAsync();
        var backupReview = await fixture.Backups.EncryptedDrawingsAsync();
        await fixture.Backups.CreateAsync();
        await Assert.ThrowsExactlyAsync<IOException>(() => fixture.Library.DeleteAfterLostKeyAsync(reviewed, fixture.History, fixture.Backups, backupReview));
        Assert.HasCount(1, await fixture.Library.ListAsync());
        backupReview = await fixture.Backups.EncryptedDrawingsAsync();
        FailOnceWriter writer = new();
        using LibraryBackupStore interrupted = new(fixture.Root, fixture.Backups.BackupsPath, writer);
        await Assert.ThrowsExactlyAsync<IOException>(() => fixture.Library.DeleteAfterLostKeyAsync(reviewed, fixture.History, interrupted, backupReview));
        Assert.HasCount(0, await fixture.Library.ListAsync());
        Assert.HasCount(1, await fixture.Backups.EncryptedDrawingsAsync());
        await fixture.Library.DeleteAfterLostKeyAsync([], fixture.History, interrupted, backupReview);
        Assert.HasCount(0, await fixture.Backups.EncryptedDrawingsAsync());
    }

    [TestMethod]
    public async Task InvalidDrawingDoesNotPreventUnlockingOtherFilesAndCanBeDeletedIndividually()
    {
        using Fixture fixture = new(); string key = LockedContentEnvelope.GenerateRecoveryKey();
        await fixture.DrawingAsync("default/A.excalidraw", key);
        string damaged = await fixture.DrawingAsync("default/B.excalidraw", key);
        await File.WriteAllTextAsync(damaged, "{\"magic\":\"EDZENC\"}");
        Assert.AreEqual(1, await fixture.Library.UnlockMatchingAsync(key));
        var bad = (await fixture.Library.ListAsync()).Single(file => file.Path == damaged);
        Assert.IsFalse(bad.IsUnlocked);
        await fixture.Library.DeleteFileAsync(bad, fixture.History);
        Assert.HasCount(1, await fixture.Library.ListAsync());
    }

    [TestMethod]
    public async Task ResetKeySupportsMultiplePreviouslyUnlockedKeysAndUpdatesDeletedMetadata()
    {
        using Fixture fixture = new(); string a = LockedContentEnvelope.GenerateRecoveryKey(), b = LockedContentEnvelope.GenerateRecoveryKey(), next = LockedContentEnvelope.GenerateRecoveryKey();
        await fixture.DrawingAsync("default/A.excalidraw", a);
        string deleted = await fixture.DrawingAsync("default/B.excalidraw", b); fixture.Catalog.MoveToTrash(deleted);
        await fixture.Backups.CreateAsync();
        RecoveryKeyMigration migration = new(Path.Combine(fixture.DirectoryPath, "migration"), new AtomicFileDocumentStore(), fixture.Catalog);
        string[] roots = [fixture.Root, Path.Combine(fixture.DirectoryPath, "catalog"), fixture.Backups.BackupsPath, Path.Combine(fixture.DirectoryPath, "history")];
        await migration.PrepareAsync(roots, a, next, [a, b]);
        await migration.ResumeAsync(roots);
        Assert.AreEqual(2, await fixture.Library.UnlockMatchingAsync(next));
        foreach (var file in await fixture.Library.ListAsync())
        {
            Assert.IsNotNull(LockedContentEnvelope.Decrypt(await File.ReadAllBytesAsync(file.Path), next));
            byte[] metadata = fixture.Catalog.ReadItemMetadata(file.File.ItemId, "history")!;
            var checkpoint = JsonSerializer.Deserialize<FileHistoryCheckpoint[]>(metadata, JsonOptions)!.Single();
            byte[] snapshot = await File.ReadAllBytesAsync(Path.Combine(fixture.DirectoryPath, "history", "snapshots", $"{checkpoint.ContentId:N}.excalidraw"));
            Assert.AreEqual(checkpoint.ContentHash, DocumentFileAccess.ComputeVersion(snapshot));
            Assert.IsNotNull(LockedContentEnvelope.Decrypt(snapshot, next));
            Assert.IsNotNull(LockedContentEnvelope.Decrypt(fixture.Catalog.ReadItemMetadata(file.File.ItemId, "presentation")!, next));
        }
    }

    private sealed class FailOnceWriter : IAtomicDocumentStore
    {
        private bool failed;
        public Task WriteAsync(string destinationPath, ReadOnlyMemory<byte> content, CancellationToken cancellationToken = default)
        {
            if (!failed) { failed = true; throw new IOException("Simulated backup manifest failure"); }
            return new AtomicFileDocumentStore().WriteAsync(destinationPath, content, cancellationToken);
        }
    }

    private sealed class Fixture : IDisposable
    {
        public string DirectoryPath { get; } = Directory.CreateTempSubdirectory("ExcalidrawZ.Security.Management.").FullName;
        public string Root => Path.Combine(DirectoryPath, "drawings");
        public LibraryCatalog Catalog { get; }
        public ProtectedDocumentStore Documents { get; } = new(new AtomicFileDocumentStore());
        public FileHistoryStore History { get; }
        public PresentationConfigurationStore Presentations { get; }
        public LibraryBackupStore Backups { get; }
        public LockedContentLibrary Library { get; }
        public Fixture()
        {
            Catalog = new(Root, Path.Combine(DirectoryPath, "catalog", "library.sqlite3")); Catalog.Initialize();
            History = new(Path.Combine(DirectoryPath, "history")) { Catalog = Catalog };
            History.DecodeSnapshot = (owner, bytes, id) => Documents.DecodeRelated(owner, bytes, "checkpoint", id.ToString());
            Presentations = new(Path.Combine(DirectoryPath, "presentation.json")) { Catalog = Catalog };
            Backups = new(Root, Path.Combine(DirectoryPath, "backups"), new AtomicFileDocumentStore());
            Library = new(Catalog, Documents);
        }
        public async Task<string> DrawingAsync(string relative, string? key = null)
        {
            string path = Path.GetFullPath(Path.Combine(Root, relative)); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var document = ExcalidrawDocument.CreateEmpty(); await File.WriteAllTextAsync(path, document.ToJson()); Catalog.RegisterFile(path);
            if (key is not null)
            {
                await History.RecordAsync(path, document);
                await Presentations.SaveAsync(PresentationConfigurationStore.FileKey(path), new() { Pages = [new("frame")] });
                await Documents.LockAsync(path, key, async (id, recovery) => { await History.ProtectAsync(path, recovery); await Presentations.ProtectAsync(path, recovery, id); });
            }
            return path;
        }
        public void Dispose() { History.Dispose(); Presentations.Dispose(); Backups.Dispose(); Documents.Dispose(); Directory.Delete(DirectoryPath, true); }
    }
}
