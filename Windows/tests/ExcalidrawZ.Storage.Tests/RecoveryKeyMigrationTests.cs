using System.Text;
using System.Text.Json.Nodes;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Storage.Documents;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Storage.Tests;

[TestClass]
public sealed class RecoveryKeyMigrationTests
{
    [TestMethod]
    public async Task RotationKeepsBackupAndHistoryHashesValidAndMigratesNestedMetadata()
    {
        string root = Directory.CreateTempSubdirectory("ExcalidrawZ.KeyRotation.").FullName;
        try
        {
            string drawings = Path.Combine(root, "drawings"), backupsPath = Path.Combine(root, "backups"), journal = Path.Combine(root, "journal"); Directory.CreateDirectory(drawings);
            string oldKey = LockedContentEnvelope.GenerateRecoveryKey(), newKey = LockedContentEnvelope.GenerateRecoveryKey();
            string file = Path.Combine(drawings, "A.EXCALIDRAW");
            byte[] original = Encoding.UTF8.GetBytes(ExcalidrawDocument.CreateEmpty().ToJson());
            await File.WriteAllBytesAsync(file, LockedContentEnvelope.Encrypt(original, oldKey, "file", "A"));
            using LibraryBackupStore backup = new(drawings, backupsPath, new AtomicFileDocumentStore());
            await backup.CreateAsync();
            await backup.CreateAsync();
            string metadata = Path.Combine(drawings, "configuration.json");
            await File.WriteAllTextAsync(metadata, new JsonObject
            {
                ["drawing"] = JsonNode.Parse(LockedContentEnvelope.Encrypt("notes"u8, oldKey, "presentation", "A")),
                ["unrelated"] = new JsonObject { ["magic"] = 7 },
            }.ToJsonString());
            RecoveryKeyMigration migration = new(journal, new AtomicFileDocumentStore()); await migration.PrepareAsync([drawings, backupsPath], oldKey, newKey);
            CollectionAssert.AreEqual(original, LockedContentEnvelope.Decrypt(await File.ReadAllBytesAsync(file), oldKey)); // Staging does not modify originals.
            await migration.ResumeAsync([drawings, backupsPath]); Assert.IsFalse(migration.IsPending);
            CollectionAssert.AreEqual(original, LockedContentEnvelope.Decrypt(await File.ReadAllBytesAsync(file), newKey));
            var updated = await backup.ListAsync();
            Assert.HasCount(2, updated);
            foreach (var record in updated)
            {
                byte[] saved = await backup.ReadFileAsync(record, "A.EXCALIDRAW");
                CollectionAssert.AreEqual(original, LockedContentEnvelope.Decrypt(saved, newKey));
            }
            var migratedMetadata = JsonNode.Parse(await File.ReadAllTextAsync(metadata))!;
            Assert.AreEqual(7, migratedMetadata["unrelated"]!["magic"]!.GetValue<int>());
            var notes = migratedMetadata["drawing"]!;
            Assert.AreEqual("notes", Encoding.UTF8.GetString(LockedContentEnvelope.Decrypt(Encoding.UTF8.GetBytes(notes.ToJsonString()), newKey)));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public async Task ASecondRotationWaitsAndCanCancelUntilTheFirstReleasesTheJournal()
    {
        string root = Directory.CreateTempSubdirectory("ExcalidrawZ.KeyRotation.").FullName;
        try
        {
            var first = new RecoveryKeyMigration(root, new AtomicFileDocumentStore());
            var second = new RecoveryKeyMigration(root, new AtomicFileDocumentStore());
            using (await first.AcquireLeaseAsync())
            {
                using var cancel = new CancellationTokenSource();
                var waiting = second.AcquireLeaseAsync(cancel.Token);
                Assert.IsFalse(waiting.IsCompleted);
                await cancel.CancelAsync();
                await Assert.ThrowsAsync<OperationCanceledException>(async () => { using var unexpected = await waiting; });
            }
            using var resumed = await second.AcquireLeaseAsync().WaitAsync(TimeSpan.FromSeconds(3));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public async Task KeyPublicationFailureLeavesMigrationReplayable()
    {
        string root = Directory.CreateTempSubdirectory("ExcalidrawZ.KeyRotation.").FullName;
        try
        {
            string drawings = Directory.CreateDirectory(Path.Combine(root, "drawings")).FullName;
            string journal = Path.Combine(root, "journal");
            string file = Path.Combine(drawings, "A.excalidraw");
            string oldKey = LockedContentEnvelope.GenerateRecoveryKey(), newKey = LockedContentEnvelope.GenerateRecoveryKey();
            await File.WriteAllBytesAsync(file, LockedContentEnvelope.Encrypt("content"u8, oldKey, "file", "A"));
            var migration = new RecoveryKeyMigration(journal, new AtomicFileDocumentStore());
            await migration.PrepareAsync([drawings], oldKey, newKey);

            await Assert.ThrowsExactlyAsync<IOException>(() =>
                migration.ResumeAsync([drawings], () => throw new IOException("Credential store unavailable.")));

            Assert.IsTrue(migration.IsPending);
            byte[] published = await File.ReadAllBytesAsync(file);
            Assert.AreEqual("content", Encoding.UTF8.GetString(LockedContentEnvelope.Decrypt(published, newKey)));

            var restarted = new RecoveryKeyMigration(journal, new AtomicFileDocumentStore());
            bool publishedKey = false;
            await restarted.ResumeAsync([drawings], () => { Assert.IsTrue(restarted.IsPending); publishedKey = true; });
            Assert.IsTrue(publishedKey);
            Assert.IsFalse(restarted.IsPending);
            CollectionAssert.AreEqual(published, await File.ReadAllBytesAsync(file));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public async Task JournalResumesAfterInterruptedPublishAndRejectsExternalChanges()
    {
        string root = Directory.CreateTempSubdirectory("ExcalidrawZ.KeyRotation.").FullName;
        try
        {
            string drawings = Path.Combine(root, "drawings"), journal = Path.Combine(root, "journal"); Directory.CreateDirectory(drawings);
            string oldKey = LockedContentEnvelope.GenerateRecoveryKey(), newKey = LockedContentEnvelope.GenerateRecoveryKey();
            foreach (string name in new[] { "A", "B" }) await File.WriteAllBytesAsync(Path.Combine(drawings, name + ".excalidraw"), LockedContentEnvelope.Encrypt("content"u8, oldKey, "file", name));
            RecoveryKeyMigration migration = new(journal, new AtomicFileDocumentStore()); await migration.PrepareAsync([drawings], oldKey, newKey);
            await Assert.ThrowsExactlyAsync<IOException>(() => new RecoveryKeyMigration(journal, new FailAfterOne()).ResumeAsync([drawings]));
            Assert.IsTrue(migration.IsPending); await migration.ResumeAsync([drawings]); Assert.IsFalse(migration.IsPending);
            foreach (string path in Directory.EnumerateFiles(drawings)) Assert.AreEqual("content", Encoding.UTF8.GetString(LockedContentEnvelope.Decrypt(await File.ReadAllBytesAsync(path), newKey)));
            await migration.PrepareAsync([drawings], newKey, oldKey); await File.WriteAllTextAsync(Path.Combine(drawings, "A.excalidraw"), "external change");
            await Assert.ThrowsExactlyAsync<IOException>(() => migration.ResumeAsync([drawings]));
            Assert.AreEqual("external change", await File.ReadAllTextAsync(Path.Combine(drawings, "A.excalidraw")));
        }
        finally { Directory.Delete(root, true); }
    }
    private sealed class FailAfterOne : IAtomicDocumentStore
    {
        private int writes;
        public Task WriteAsync(string path, ReadOnlyMemory<byte> bytes, CancellationToken token = default) => writes++ == 0 ? new AtomicFileDocumentStore().WriteAsync(path, bytes, token) : throw new IOException("Interrupted");
    }
}
