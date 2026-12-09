using System.Text;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Storage.Documents;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Storage.Tests;

[TestClass]
public sealed class ProtectedDocumentStoreTests
{
    [TestMethod]
    public async Task RecoveringADeletedLockedDrawingKeepsItsCopyEncryptedAndNeverOverwrites()
    {
        using TestDirectory directory = new();
        using ProtectedDocumentStore store = new(new AtomicFileDocumentStore());
        string source = Path.Combine(directory.Path, "Original.excalidraw");
        string destination = Path.Combine(directory.Path, "Recovered.excalidraw");
        string key = LockedContentEnvelope.GenerateRecoveryKey();
        string drawing = ExcalidrawDocument.CreateEmpty().ToJson();
        await File.WriteAllTextAsync(source, drawing);
        await store.LockAsync(source, key, (_, _) => Task.CompletedTask);
        await store.UnlockAsync(source, key);
        string? protectionId = (await store.ReadAsync(source)).ProtectionId;
        Assert.IsNotNull(protectionId);
        File.Delete(source);

        await File.WriteAllTextAsync(destination, "occupied");
        await Assert.ThrowsAsync<IOException>(() => store.WriteRecoveredCopyAsync(destination, Encoding.UTF8.GetBytes(drawing), protectionId));
        Assert.AreEqual("occupied", await File.ReadAllTextAsync(destination));
        File.Delete(destination);

        string version = await store.WriteRecoveredCopyAsync(destination, Encoding.UTF8.GetBytes(drawing), protectionId);
        byte[] written = await File.ReadAllBytesAsync(destination);
        Assert.IsTrue(LockedContentEnvelope.IsLocked(written));
        Assert.AreEqual(version, DocumentFileAccess.ComputeVersion(written));
        Assert.AreEqual(drawing, Encoding.UTF8.GetString((await store.ReadAsync(destination)).Content));
        Assert.IsFalse(File.Exists(source));

        store.RevokeReadAccess();
        string blocked = Path.Combine(directory.Path, "Blocked.excalidraw");
        await Assert.ThrowsExactlyAsync<LockedDocumentException>(() => store.WriteRecoveredCopyAsync(blocked, Encoding.UTF8.GetBytes(drawing), protectionId));
        Assert.IsFalse(File.Exists(blocked));
    }

    [TestMethod]
    public async Task RevokingReadsImmediatelyDeniesCachedAccessWhilePendingSavesRemainEncrypted()
    {
        using TestDirectory directory = new(); string path = Path.Combine(directory.Path, "A.excalidraw"), key = LockedContentEnvelope.GenerateRecoveryKey();
        await File.WriteAllTextAsync(path, ExcalidrawDocument.CreateEmpty().ToJson()); using ProtectedDocumentStore store = new(new AtomicFileDocumentStore());
        await store.LockAsync(path, key, (_, _) => Task.CompletedTask); await store.UnlockAsync(path, key);
        store.RevokeReadAccess(); await Assert.ThrowsExactlyAsync<LockedDocumentException>(() => store.ReadAsync(path));
        await store.WriteTextAsync(path, ExcalidrawDocument.CreateEmpty().ToJson()); Assert.IsTrue(LockedContentEnvelope.IsLocked(await File.ReadAllBytesAsync(path)));
        Assert.ThrowsExactly<LockedDocumentException>(() => store.DecodeRelated(path, "{}"u8.ToArray(), "checkpoint", "id"));
        store.RelockAll(); Assert.IsTrue(store.IsKnownProtected(path));
        await store.UnlockAsync(path, key); _ = await store.ReadAsync(path);
    }
    [TestMethod]
    public async Task SavesStayEncryptedAndVersionsMatchCiphertext()
    {
        using TestDirectory directory = new();
        string path = Path.Combine(directory.Path, "A.excalidraw"), key = LockedContentEnvelope.GenerateRecoveryKey();
        string original = ExcalidrawDocument.CreateEmpty().ToJson(); await File.WriteAllTextAsync(path, original);
        using ProtectedDocumentStore store = new(new AtomicFileDocumentStore());
        await store.LockAsync(path, key, (_, _) => Task.CompletedTask);
        await Assert.ThrowsExactlyAsync<LockedDocumentException>(() => store.ReadAsync(path));
        await Assert.ThrowsExactlyAsync<LockedDocumentException>(() => store.WriteAsync(path, "{}"u8.ToArray()));
        await store.UnlockAsync(path, key);
        Assert.AreEqual(original, Encoding.UTF8.GetString((await store.ReadAsync(path)).Content));
        string version = await store.WriteWithVersionAsync(path, Encoding.UTF8.GetBytes(original));
        byte[] raw = await File.ReadAllBytesAsync(path);
        Assert.IsTrue(LockedContentEnvelope.IsLocked(raw)); Assert.AreEqual(DocumentFileAccess.ComputeVersion(raw), version);
        store.RelockAll(); await Assert.ThrowsExactlyAsync<LockedDocumentException>(() => store.ReadAsync(path));
    }

    [TestMethod]
    public async Task LockMigratesHistoryAndRestoreKeepsEncryption()
    {
        using TestDirectory directory = new();
        string path = Path.Combine(directory.Path, "A.excalidraw"), key = LockedContentEnvelope.GenerateRecoveryKey();
        var document = ExcalidrawDocument.CreateEmpty(); await File.WriteAllTextAsync(path, document.ToJson());
        using ProtectedDocumentStore store = new(new AtomicFileDocumentStore());
        using FileHistoryStore history = new(Path.Combine(directory.Path, "history"));
        history.EncodeSnapshot = (owner, bytes, id) => store.EncodeRelated(owner, bytes, "checkpoint", id.ToString());
        history.DecodeSnapshot = (owner, bytes, id) => store.DecodeRelated(owner, bytes, "checkpoint", id.ToString());
        await history.RecordAsync(path, document);
        await store.LockAsync(path, key, (_, recovery) => history.ProtectAsync(path, recovery));
        Assert.IsTrue(Directory.GetFiles(Path.Combine(directory.Path, "history", "snapshots")).All(file => LockedContentEnvelope.IsLocked(File.ReadAllBytes(file))));
        await store.UnlockAsync(path, key);
        var checkpoint = (await history.LoadAsync(path))[0]; var restored = await history.ReadDocumentAsync(path, checkpoint);
        string? reloadedVersion = null;
        await new FileHistoryRestorer(history, store).RestoreAsync(path, restored, (await store.ReadAsync(path)).Version,
            (_, version) => { reloadedVersion = version; return Task.CompletedTask; });
        byte[] raw = await File.ReadAllBytesAsync(path);
        Assert.IsTrue(LockedContentEnvelope.IsLocked(raw)); Assert.AreEqual(DocumentFileAccess.ComputeVersion(raw), reloadedVersion);
    }
    [TestMethod]
    public async Task InterruptedLockCanResumeUsingTheSameContentIdentity()
    {
        using TestDirectory directory = new(); string path = Path.Combine(directory.Path, "A.excalidraw");
        string clear = ExcalidrawDocument.CreateEmpty().ToJson(), key = LockedContentEnvelope.GenerateRecoveryKey(), id = Guid.NewGuid().ToString();
        await File.WriteAllTextAsync(path, clear); using ProtectedDocumentStore store = new(new AtomicFileDocumentStore());
        await Assert.ThrowsExactlyAsync<IOException>(() => store.LockAsync(path, key, (seenId, _) => { Assert.AreEqual(id, seenId); throw new IOException("Interrupted"); }, contentId: id));
        Assert.AreEqual(clear, await File.ReadAllTextAsync(path));
        await store.LockAsync(path, key, (seenId, _) => { Assert.AreEqual(id, seenId); return Task.CompletedTask; }, contentId: id);
        Assert.AreEqual(id, LockedContentEnvelope.Inspect(await File.ReadAllBytesAsync(path)).ContentId);
        await store.UnlockAsync(path, key); Assert.AreEqual(clear, Encoding.UTF8.GetString((await store.ReadAsync(path)).Content));
    }

    [TestMethod]
    public async Task MissingProtectedDrawingCannotBeRecreatedAsPlaintextByASaveOrHistoryWrite()
    {
        using TestDirectory directory = new(); string path = Path.Combine(directory.Path, "A.excalidraw");
        string key = LockedContentEnvelope.GenerateRecoveryKey(); byte[] clear = Encoding.UTF8.GetBytes(ExcalidrawDocument.CreateEmpty().ToJson());
        using ProtectedDocumentStore store = new(new AtomicFileDocumentStore());
        await File.WriteAllBytesAsync(path, clear); await store.LockAsync(path, key, (_, _) => Task.CompletedTask); await store.UnlockAsync(path, key);
        File.Delete(path);
        await Assert.ThrowsAsync<IOException>(() => store.WriteAsync(path, clear));
        Assert.Throws<IOException>(() => store.EncodeRelated(path, clear, "checkpoint", "checkpoint-id"));
        Assert.IsFalse(File.Exists(path));
    }

    [TestMethod]
    public async Task LockingAnAlreadyEncryptedDrawingPreservesItsOriginalKeyAndBytes()
    {
        using TestDirectory directory = new(); string path = Path.Combine(directory.Path, "A.excalidraw"), key = LockedContentEnvelope.GenerateRecoveryKey();
        await File.WriteAllTextAsync(path, ExcalidrawDocument.CreateEmpty().ToJson());
        using ProtectedDocumentStore store = new(new AtomicFileDocumentStore());
        await store.LockAsync(path, key, (_, _) => Task.CompletedTask); await store.UnlockAsync(path, key);
        byte[] original = await File.ReadAllBytesAsync(path);
        await store.LockAsync(path, LockedContentEnvelope.GenerateRecoveryKey(), (_, _) => throw new InvalidOperationException("An existing lock must not be replaced."));
        CollectionAssert.AreEqual(original, await File.ReadAllBytesAsync(path));
        Assert.IsFalse(store.IsUnlocked(path)); await store.UnlockAsync(path, key);
        _ = await store.ReadAsync(path);
    }

    [TestMethod]
    public async Task EncryptedJsonDrawingKeepsItsEncryptionWhenSaved()
    {
        using TestDirectory directory = new(); string path = Path.Combine(directory.Path, "Drawing.json"), key = LockedContentEnvelope.GenerateRecoveryKey();
        byte[] clear = Encoding.UTF8.GetBytes(ExcalidrawDocument.CreateEmpty().ToJson());
        await File.WriteAllBytesAsync(path, LockedContentEnvelope.Encrypt(clear, key, "file", "drawing"));
        using ProtectedDocumentStore store = new(new AtomicFileDocumentStore());
        await store.UnlockAsync(path, key); await store.WriteAsync(path, clear);
        byte[] saved = await File.ReadAllBytesAsync(path);
        Assert.IsTrue(LockedContentEnvelope.IsLocked(saved)); CollectionAssert.AreEqual(clear, LockedContentEnvelope.Decrypt(saved, key));
    }

    [TestMethod]
    public async Task AnEncryptedCheckpointCannotBeSubstitutedForAnEncryptedDrawing()
    {
        using TestDirectory directory = new(); string path = Path.Combine(directory.Path, "Drawing.excalidraw"), key = LockedContentEnvelope.GenerateRecoveryKey();
        byte[] clear = Encoding.UTF8.GetBytes(ExcalidrawDocument.CreateEmpty().ToJson());
        await File.WriteAllBytesAsync(path, LockedContentEnvelope.Encrypt(clear, key, "checkpoint", "drawing"));
        using ProtectedDocumentStore store = new(new AtomicFileDocumentStore());
        await Assert.ThrowsAsync<System.Security.Cryptography.CryptographicException>(() => store.UnlockAsync(path, key));
        Assert.IsFalse(store.IsUnlocked(path));
    }

    [TestMethod]
    public async Task ADelayedCanvasLoadCannotRevealContentAfterItsUnlockSessionEnds()
    {
        using TestDirectory directory = new(); string path = Path.Combine(directory.Path, "A.excalidraw"), key = LockedContentEnvelope.GenerateRecoveryKey();
        await File.WriteAllTextAsync(path, ExcalidrawDocument.CreateEmpty().ToJson());
        using ProtectedDocumentStore store = new(new AtomicFileDocumentStore());
        await store.LockAsync(path, key, (_, _) => Task.CompletedTask); await store.UnlockAsync(path, key);
        _ = await store.ReadAsync(path); long paintAccess = store.CaptureReadAccess(path);
        store.RevokeReadAccess();
        Assert.ThrowsExactly<LockedDocumentException>(() => store.EnsureReadAccess(path, paintAccess));
        store.RelockAll(); await store.UnlockAsync(path, key);
        Assert.ThrowsExactly<LockedDocumentException>(() => store.EnsureReadAccess(path, paintAccess));
        store.EnsureReadAccess(path, store.CaptureReadAccess(path));
    }

    [TestMethod]
    public async Task ExternalPlaintextReplacementDoesNotSilentlyDowngradeAProtectedSave()
    {
        using TestDirectory directory = new(); string path = Path.Combine(directory.Path, "A.excalidraw");
        string key = LockedContentEnvelope.GenerateRecoveryKey(); byte[] clear = Encoding.UTF8.GetBytes(ExcalidrawDocument.CreateEmpty().ToJson());
        using ProtectedDocumentStore store = new(new AtomicFileDocumentStore());
        await File.WriteAllBytesAsync(path, clear); await store.LockAsync(path, key, (_, _) => Task.CompletedTask); await store.UnlockAsync(path, key);
        await File.WriteAllTextAsync(path, "external replacement");
        await Assert.ThrowsAsync<IOException>(() => store.WriteAsync(path, clear));
        Assert.Throws<IOException>(() => store.EncodeRelated(path, clear, "checkpoint", "checkpoint-id"));
        Assert.AreEqual("external replacement", await File.ReadAllTextAsync(path));
    }

    [TestMethod]
    public async Task SessionRevocationDuringUnprotectWriteKeepsTheEncryptedOriginal()
    {
        using TestDirectory directory = new(); string path = Path.Combine(directory.Path, "A.excalidraw");
        string key = LockedContentEnvelope.GenerateRecoveryKey();
        await File.WriteAllTextAsync(path, ExcalidrawDocument.CreateEmpty().ToJson());
        RevokingWriter writer = new(); using ProtectedDocumentStore store = new(writer);
        await store.LockAsync(path, key, (_, _) => Task.CompletedTask); await store.UnlockAsync(path, key);
        byte[] original = await File.ReadAllBytesAsync(path);
        writer.BeforeWrite = store.RevokeReadAccess;
        await Assert.ThrowsAsync<OperationCanceledException>(() => store.RemoveLockAsync(path, (_, _) => Task.CompletedTask));
        CollectionAssert.AreEqual(original, await File.ReadAllBytesAsync(path));
    }

    [TestMethod]
    public async Task ExplicitNewDocumentCanReuseTheNameOfADeletedProtectedFile()
    {
        using TestDirectory directory = new();
        using ProtectedDocumentStore store = new(new AtomicFileDocumentStore());
        DefaultLibraryDocumentService library = new(store, directory.Path);
        var first = await library.CreateAsync(); string key = LockedContentEnvelope.GenerateRecoveryKey();
        await store.LockAsync(first.Path, key, (_, _) => Task.CompletedTask); File.Delete(first.Path);
        var next = await library.CreateAsync();
        Assert.AreEqual(first.Path, next.Path); Assert.IsFalse(store.IsKnownProtected(next.Path));
        _ = await store.ReadAsync(next.Path);
    }

    [TestMethod]
    public async Task FailedExplicitCreationDoesNotPermitAnOldProtectedAutosaveToWritePlaintext()
    {
        using TestDirectory directory = new(); RevokingWriter writer = new();
        using ProtectedDocumentStore store = new(writer); DefaultLibraryDocumentService library = new(store, directory.Path);
        var first = await library.CreateAsync(); string key = LockedContentEnvelope.GenerateRecoveryKey();
        await store.LockAsync(first.Path, key, (_, _) => Task.CompletedTask); File.Delete(first.Path);
        writer.BeforeWrite = () => throw new IOException("Simulated creation failure");
        await Assert.ThrowsExactlyAsync<IOException>(() => library.CreateAsync());
        writer.BeforeWrite = null;
        await Assert.ThrowsExactlyAsync<IOException>(() => store.WriteTextAsync(first.Path, ExcalidrawDocument.CreateEmpty().ToJson()));
        Assert.IsFalse(File.Exists(first.Path));
    }

    private sealed class RevokingWriter : IAtomicDocumentStore
    {
        public Action? BeforeWrite { get; set; }
        public Task WriteAsync(string path, ReadOnlyMemory<byte> bytes, CancellationToken token = default)
        {
            BeforeWrite?.Invoke(); return new AtomicFileDocumentStore().WriteAsync(path, bytes, token);
        }
    }

    private sealed class TestDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("ExcalidrawZ.Security.Tests.").FullName;
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
