using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Domain.Presentation;
using ExcalidrawZ.Storage.Documents;
using ExcalidrawZ.Storage.Presentation;
using ExcalidrawZ.Storage.Preferences;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Storage.Tests;

[TestClass]
public sealed class LibraryCatalogTests
{
    [TestMethod]
    public async Task SeparateEditorsCanSaveMetadataForDifferentDrawings()
    {
        using TemporaryDirectory temp = new();
        LibraryCatalog first = Create(temp.Path);
        string firstPath = Drawing(Directory.CreateDirectory(Path.Combine(first.RootPath, "A")).FullName);
        first.RegisterFile(firstPath);
        LibraryCatalog second = new(first.RootPath, first.DatabasePath);
        second.Initialize();
        string secondPath = Drawing(Directory.CreateDirectory(Path.Combine(first.RootPath, "B")).FullName);
        second.RegisterFile(secondPath);
        const string firstFrame = "frame-a", secondFrame = "frame-b";
        var drawing = ExcalidrawDocument.CreateEmpty();

        string history = Path.Combine(temp.Path, "history");
        PausedMetadataWriter historyWriter = new();
        using FileHistoryStore firstHistory = new(history, historyWriter) { Catalog = first };
        using FileHistoryStore secondHistory = new(history) { Catalog = second };
        Task saveFirstHistory = firstHistory.RecordAsync(firstPath, drawing);
        await historyWriter.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Task saveSecondHistory = secondHistory.RecordAsync(secondPath, drawing);
        historyWriter.Resume.TrySetResult();
        await Task.WhenAll(saveFirstHistory, saveSecondHistory);
        Assert.HasCount(1, await firstHistory.LoadAsync(firstPath));
        Assert.HasCount(1, await firstHistory.LoadAsync(secondPath));

        string presentation = Path.Combine(temp.Path, "presentation.json");
        PausedMetadataWriter presentationWriter = new();
        using PresentationConfigurationStore firstPresentation = new(presentation, presentationWriter) { Catalog = first };
        using PresentationConfigurationStore secondPresentation = new(presentation) { Catalog = second };
        string firstKey = PresentationConfigurationStore.FileKey(firstPath);
        string secondKey = PresentationConfigurationStore.FileKey(secondPath);
        Task saveFirstPresentation = firstPresentation.SaveAsync(firstKey, new() { Pages = [new(firstFrame)] });
        await presentationWriter.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Task saveSecondPresentation = secondPresentation.SaveAsync(secondKey, new() { Pages = [new(secondFrame)] });
        presentationWriter.Resume.TrySetResult();
        await Task.WhenAll(saveFirstPresentation, saveSecondPresentation);
        Assert.AreEqual(firstFrame, (await firstPresentation.LoadAsync(firstKey)).Pages.Single().FrameId);
        Assert.AreEqual(secondFrame, (await firstPresentation.LoadAsync(secondKey)).Pages.Single().FrameId);
    }

    private sealed class PausedMetadataWriter : IAtomicDocumentStore
    {
        private readonly AtomicFileDocumentStore writer = new();
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task WriteAsync(string destinationPath, ReadOnlyMemory<byte> content, CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            await Resume.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
            await writer.WriteAsync(destinationPath, content, cancellationToken);
        }
    }

    [TestMethod]
    public void DeletedCardPreviewUsesRetainedBytesAndRejectsStaleOrUnknownEntries()
    {
        using TemporaryDirectory temp = new(); var catalog = Create(temp.Path);
        string folder = Directory.CreateDirectory(Path.Combine(catalog.RootPath, "Ideas")).FullName, file = Drawing(folder);
        catalog.RegisterFile(file);
        string original = File.ReadAllText(file); var entry = catalog.MoveToTrash(file);
        string retained = catalog.TrashContentPath(entry.Id);
        Assert.IsFalse(File.Exists(file)); Assert.AreNotEqual(file, retained); Assert.AreEqual(original, File.ReadAllText(retained));
        Assert.ThrowsExactly<FileNotFoundException>(() => catalog.TrashContentPath(Guid.NewGuid()));
        catalog.RestoreFromTrash(entry.Id);
        Assert.ThrowsExactly<FileNotFoundException>(() => catalog.TrashContentPath(entry.Id));
        var group = catalog.MoveToTrash(folder);
        Assert.AreEqual(original, File.ReadAllText(Path.Combine(catalog.TrashContentPath(group.Id), "Drawing.excalidraw")));
        catalog.DeleteFromTrash(group.Id);
        Assert.ThrowsExactly<FileNotFoundException>(() => catalog.TrashContentPath(group.Id));
    }

    [TestMethod]
    [DataRow("restart")]
    [DataRow("recover")]
    [DataRow("delete")]
    public void CompletesRestoreAfterBytesMovedBeforeCatalogCommit(string nextAction)
    {
        using TemporaryDirectory temp = new(); var catalog = Create(temp.Path);
        string group = Directory.CreateDirectory(Path.Combine(catalog.RootPath, "Work")).FullName, file = Drawing(group);
        var original = catalog.RegisterFile(file);
        catalog.ReplaceMetadata("presentation", new Dictionary<string, byte[]> { [file] = "notes"u8.ToArray() });
        var trash = catalog.MoveToTrash(group);
        // Reproduce the durable intent and filesystem state of an interrupted restore.
        using (var connection = new SqliteConnection($"Data Source={catalog.DatabasePath};Pooling=False"))
        {
            connection.Open(); using var command = connection.CreateCommand();
            command.CommandText = "UPDATE trash_entries SET restore_path='Work' WHERE id=$id";
            command.Parameters.AddWithValue("$id", trash.Id.ToString()); command.ExecuteNonQuery();
        }
        Directory.Move(Path.Combine(catalog.TrashPath, trash.Id.ToString("N"), "content.excalidraw"), group);
        if (nextAction == "restart")
        {
            catalog = new LibraryCatalog(catalog.RootPath, catalog.DatabasePath);
            catalog.Initialize();
        }
        else if (nextAction == "recover") Assert.AreEqual(group, catalog.RestoreFromTrash(trash.Id));
        else Assert.ThrowsExactly<InvalidOperationException>(() => catalog.DeleteFromTrash(trash.Id));
        Assert.HasCount(0, catalog.TrashItems()); Assert.AreEqual(original.Id, catalog.Find(file)!.Id);
        CollectionAssert.AreEqual("notes"u8.ToArray(), catalog.ReadMetadata("presentation").Single().Content);
    }

    [TestMethod]
    public async Task TrashRestoresRealHistoryAndSpeakerNotesThenPurgesOnlyItsOwnSnapshots()
    {
        using TemporaryDirectory temp = new(); var catalog = Create(temp.Path);
        string file = Path.Combine(catalog.RootPath, "default", "A.excalidraw"), other = Path.Combine(catalog.RootPath, "default", "B.excalidraw");
        await File.WriteAllTextAsync(file, ExcalidrawDocument.CreateEmpty().ToJson()); await File.WriteAllTextAsync(other, ExcalidrawDocument.CreateEmpty().ToJson());
        catalog.RegisterFile(file); catalog.RegisterFile(other);
        using FileHistoryStore history = new(Path.Combine(temp.Path, "history")) { Catalog = catalog };
        using PresentationConfigurationStore slides = new(Path.Combine(temp.Path, "slides.json")) { Catalog = catalog };
        var checkpoint = await history.RecordAsync(file, ExcalidrawDocument.CreateEmpty()); var survivor = await history.RecordAsync(other, ExcalidrawDocument.CreateEmpty());
        await slides.SaveAsync(PresentationConfigurationStore.FileKey(file), new() { Pages = [new("frame", SpeakerNotes: "speaker notes")] });
        var item = catalog.MoveToTrash(file);
        await history.RecordAsync(other, ExcalidrawDocument.CreateEmpty());
        string restored = catalog.RestoreFromTrash(item.Id);
        Assert.AreEqual(checkpoint.Id, (await history.LoadAsync(restored)).Single().Id);
        Assert.AreEqual("speaker notes", (await slides.LoadAsync(PresentationConfigurationStore.FileKey(restored))).Pages.Single().SpeakerNotes);
        var removed = catalog.MoveToTrash(restored);
        catalog.DeleteFromTrash(removed.Id);
        await history.FinishTrashHistoryCleanupAsync();
        Assert.IsFalse(File.Exists(Path.Combine(temp.Path, "history", "snapshots", checkpoint.ContentId.ToString("N") + ".excalidraw")));
        Assert.IsTrue(File.Exists(Path.Combine(temp.Path, "history", "snapshots", survivor.ContentId.ToString("N") + ".excalidraw")));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task InterruptedPurgeCannotRestoreAndResumesSnapshotCleanup(bool payloadAlreadyDeleted)
    {
        using TemporaryDirectory temp = new();
        var catalog = Create(temp.Path);
        string group = Directory.CreateDirectory(Path.Combine(catalog.RootPath, "Work")).FullName;
        string drawing = Drawing(group), survivor = Drawing(catalog.RootPath);
        catalog.RegisterFile(drawing);
        catalog.RegisterFile(survivor);
        string historyRoot = Path.Combine(temp.Path, "history");
        using FileHistoryStore history = new(historyRoot) { Catalog = catalog };
        var removedCheckpoint = await history.RecordAsync(drawing, ExcalidrawDocument.CreateEmpty());
        var retainedCheckpoint = await history.RecordAsync(survivor, ExcalidrawDocument.CreateEmpty());
        var trash = catalog.MoveToTrash(group);
        string payload = catalog.TrashContentPath(trash.Id);
        using (var connection = new SqliteConnection($"Data Source={catalog.DatabasePath};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE trash_entries SET restore_path='@purge' WHERE id=$id";
            command.Parameters.AddWithValue("$id", trash.Id.ToString());
            command.ExecuteNonQuery();
        }
        if (payloadAlreadyDeleted) Directory.Delete(payload, recursive: true);
        Assert.IsTrue(catalog.TrashItems().Single().IsPurging);
        Assert.ThrowsExactly<InvalidOperationException>(() => catalog.RestoreFromTrash(trash.Id));
        Assert.ThrowsExactly<FileNotFoundException>(() => catalog.TrashContentPath(trash.Id));

        var restarted = new LibraryCatalog(catalog.RootPath, catalog.DatabasePath);
        restarted.Initialize();
        history.Catalog = restarted;
        Assert.HasCount(0, restarted.TrashItems());
        string removed = Path.Combine(historyRoot, "snapshots", $"{removedCheckpoint.ContentId:N}.excalidraw");
        Assert.IsTrue(File.Exists(removed));
        if (OperatingSystem.IsWindows())
        {
            using var locked = File.Open(removed, FileMode.Open, FileAccess.Read, FileShare.None);
            await Assert.ThrowsAsync<IOException>(() => history.FinishTrashHistoryCleanupAsync());
        }
        await history.FinishTrashHistoryCleanupAsync();
        await history.FinishTrashHistoryCleanupAsync();
        Assert.IsFalse(File.Exists(removed));
        Assert.IsTrue(File.Exists(Path.Combine(historyRoot, "snapshots", $"{retainedCheckpoint.ContentId:N}.excalidraw")));
    }
    [TestMethod]
    public void TrashRestoresIdentityMetadataAndGroupsAfterRestartWithoutOverwritingNewFiles()
    {
        using TemporaryDirectory temp = new(); var catalog = Create(temp.Path);
        string group = Path.Combine(catalog.RootPath, "Ideas"), child = Path.Combine(group, "Nested"); Directory.CreateDirectory(child);
        string file = Path.Combine(child, "A.excalidraw"); File.WriteAllText(file, "{\"elements\":[]}");
        catalog.RegisterFile(file); var original = catalog.Find(file)!;
        catalog.ReplaceMetadata("presentation", new Dictionary<string, byte[]> { [file] = "secret metadata"u8.ToArray() });
        var trash = catalog.MoveToTrash(group);
        Assert.IsFalse(Directory.Exists(group)); Assert.IsNull(catalog.Find(file));
        catalog.ReplaceMetadata("presentation", new Dictionary<string, byte[]>());
        Directory.CreateDirectory(group); File.WriteAllText(Path.Combine(group, "Unrelated.excalidraw"), "new");
        var restarted = new LibraryCatalog(catalog.RootPath, catalog.DatabasePath); restarted.Initialize();
        string restored = restarted.RestoreFromTrash(trash.Id), restoredFile = Path.Combine(restored, "Nested", "A.excalidraw");
        Assert.AreEqual(original.Id, restarted.Find(restoredFile)!.Id);
        CollectionAssert.AreEqual("secret metadata"u8.ToArray(), restarted.ReadMetadata("presentation").Single().Content);
        Assert.AreEqual("new", File.ReadAllText(Path.Combine(group, "Unrelated.excalidraw")));
        Assert.HasCount(0, restarted.TrashItems());
        var removed = restarted.MoveToTrash(restored); restarted.DeleteFromTrash(removed.Id);
        Assert.HasCount(0, restarted.TrashItems()); Assert.HasCount(0, restarted.ReadMetadata("presentation"));
    }
    [TestMethod]
    public void DeletingGroupTrashesDrawingsIndividuallyAndRecoversToDefaultAfterRestart()
    {
        using TemporaryDirectory temp = new();
        var catalog = Create(temp.Path);
        string group = Directory.CreateDirectory(Path.Combine(catalog.RootPath, "Ideas")).FullName;
        string nested = Directory.CreateDirectory(Path.Combine(group, "Nested")).FullName;
        string topDrawing = Drawing(group);
        string nestedDrawing = Drawing(nested);
        Guid drawingId = catalog.RegisterFile(nestedDrawing).Id;
        catalog.ReplaceMetadata("presentation", new Dictionary<string, byte[]> { [nestedDrawing] = "notes"u8.ToArray() });

        catalog.DeleteGroupAndTrashDrawings(group);

        Assert.IsFalse(Directory.Exists(group));
        var restarted = new LibraryCatalog(catalog.RootPath, catalog.DatabasePath);
        restarted.Initialize();
        var entries = restarted.TrashItems();
        Assert.HasCount(2, entries);
        Assert.IsTrue(entries.All(entry => entry.Kind == LibraryItemKind.File));
        string restored = restarted.RestoreFromTrash(entries.Single(entry => entry.OriginalPath == nestedDrawing).Id);
        Assert.AreEqual(Path.Combine(catalog.RootPath, "default", Path.GetFileName(nestedDrawing)), restored);
        Assert.AreEqual(drawingId, restarted.Find(restored)!.Id);
        CollectionAssert.AreEqual("notes"u8.ToArray(), restarted.ReadMetadata("presentation").Single().Content);
        Assert.AreEqual(topDrawing, restarted.TrashItems().Single().OriginalPath);
        Assert.IsFalse(Directory.Exists(group));
    }

    [TestMethod]
    public void RecoveringDrawingFollowsItsOriginalGroupAfterRename()
    {
        using TemporaryDirectory temp = new();
        var catalog = Create(temp.Path);
        string group = Directory.CreateDirectory(Path.Combine(catalog.RootPath, "Ideas")).FullName;
        string drawing = Drawing(group);
        Guid drawingId = catalog.RegisterFile(drawing).Id;
        catalog.SetRanks(new Dictionary<string, long> { [drawing] = 5 });
        var entry = catalog.MoveToTrash(drawing);
        Assert.AreEqual(5L, catalog.TrashItems().Single().Rank);
        string renamed = Path.Combine(catalog.RootPath, "Plans");
        catalog.Move(group, renamed);

        string restored = catalog.RestoreFromTrash(entry.Id);

        Assert.AreEqual(Path.Combine(renamed, Path.GetFileName(drawing)), restored);
        Assert.AreEqual(drawingId, catalog.Find(restored)!.Id);
        Assert.IsFalse(Directory.Exists(group));
    }

    [TestMethod]
    public void DeletingGroupPreservesUnrecognizedFilesAndLeavesDrawingsInPlace()
    {
        using TemporaryDirectory temp = new();
        var catalog = Create(temp.Path);
        string group = Directory.CreateDirectory(Path.Combine(catalog.RootPath, "Ideas")).FullName;
        string drawing = Drawing(group);
        catalog.RegisterFile(drawing);
        string notes = Path.Combine(group, "notes.txt");
        File.WriteAllText(notes, "keep");

        Assert.ThrowsExactly<IOException>(() => catalog.DeleteGroupAndTrashDrawings(group));

        Assert.IsTrue(File.Exists(drawing));
        Assert.AreEqual("keep", File.ReadAllText(notes));
        Assert.HasCount(0, catalog.TrashItems());
    }

    [TestMethod]
    public void ImportKeepsBytesAndStableIdentitiesAcrossRestart()
    {
        using TemporaryDirectory temp = new();
        string root = Path.Combine(temp.Path, "documents"), db = Path.Combine(temp.Path, "catalog.db");
        Directory.CreateDirectory(Path.Combine(root, "default", "Ideas"));
        string file = Path.Combine(root, "default", "Ideas", "Locked.excalidraw");
        byte[] bytes = [0, 2, 4, 254]; File.WriteAllBytes(file, bytes);
        LibraryCatalog catalog = new(root, db); catalog.Initialize("Personal", new Dictionary<string, long> { [file] = 8 });
        LibraryItem first = catalog.Find(file)!;
        Assert.AreEqual(LibraryItemKind.File, first.Kind);
        Assert.AreEqual(catalog.Find(Path.GetDirectoryName(file)!)!.Id, first.ParentId);
        Assert.AreEqual(8L, first.Rank);
        Assert.AreEqual("Personal", catalog.Find(Path.Combine(root, "default"))!.Name);
        LibraryCatalog reopened = new(root, db); reopened.Initialize("Ignored");
        Assert.AreEqual(first.Id, reopened.Find(file)!.Id);
        Assert.AreEqual("Personal", reopened.Find(Path.Combine(root, "default"))!.Name);
        CollectionAssert.AreEqual(bytes, File.ReadAllBytes(file));
    }

    [TestMethod]
    public void GroupMoveKeepsDescendantsMetadataAndRanks()
    {
        using TemporaryDirectory temp = new(); var catalog = Create(temp.Path);
        LibraryWorkspaceService workspace = new(catalog.RootPath, catalog);
        string group = workspace.CreateGroup(catalog.RootPath, "Ideas");
        string child = workspace.CreateGroup(group, "Child");
        string file = Drawing(child); Guid id = catalog.RegisterFile(file).Id;
        catalog.ImportMetadata("test", new Dictionary<string, byte[]> { [file] = [1, 2] });
        catalog.SetRanks(new Dictionary<string, long> { [file] = 4 });
        string destination = workspace.RenameGroup(group, "Work");
        string moved = Path.Combine(destination, "Child", "Drawing.excalidraw");
        Assert.AreEqual(id, catalog.Find(moved)!.Id);
        Assert.AreEqual(4L, catalog.Find(moved)!.Rank);
        Assert.AreEqual(moved, catalog.ReadMetadata("test").Single().Path);
        Assert.IsNull(catalog.Find(file));
        CollectionAssert.AreEqual(new byte[] { 1, 2 }, catalog.ReadMetadata("test").Single().Content);
    }

    [TestMethod]
    public void DeletedPathReuseAndDuplicateReceiveNewIdentities()
    {
        using TemporaryDirectory temp = new(); var catalog = Create(temp.Path);
        string file = Drawing(catalog.RootPath); Guid original = catalog.RegisterFile(file).Id;
        catalog.ImportMetadata("test", new Dictionary<string, byte[]> { [file] = [1] });
        File.Delete(file); catalog.Forget(file);
        Drawing(catalog.RootPath); Guid replacement = catalog.RegisterFile(file).Id;
        Assert.AreNotEqual(original, replacement);
        Assert.HasCount(0, catalog.ReadMetadata("test"));
        catalog.ImportMetadata("test", new Dictionary<string, byte[]> { [file] = [2] });
        Assert.HasCount(0, catalog.ReadMetadata("test"));
        string copy = new LibraryWorkspaceService(catalog.RootPath, catalog).DuplicateFile(file);
        Assert.AreNotEqual(replacement, catalog.Find(copy)!.Id);
    }

    [TestMethod]
    public async Task HistoryAndPresentationMigrateAndFollowFileIdentity()
    {
        using TemporaryDirectory temp = new();
        string root = Path.Combine(temp.Path, "documents"); Directory.CreateDirectory(root); string file = Drawing(root);
        using FileHistoryStore history = new(Path.Combine(temp.Path, "history"));
        using PresentationConfigurationStore presentation = new(Path.Combine(temp.Path, "presentation.json"));
        var checkpoint = await history.RecordAsync(file, ExcalidrawDocument.CreateEmpty());
        await presentation.SaveAsync(PresentationConfigurationStore.FileKey(file), new() { Pages = [new("frame-1")] });
        var catalog = Create(temp.Path); history.Catalog = catalog; presentation.Catalog = catalog;
        Assert.HasCount(1, await history.LoadAsync(file));
        Assert.HasCount(1, (await presentation.LoadAsync(PresentationConfigurationStore.FileKey(file))).Pages);
        string moved = new LibraryWorkspaceService(root, catalog).RenameFile(file, "Renamed");
        Assert.AreEqual(checkpoint.Id, (await history.LoadAsync(moved)).Single().Id);
        Assert.AreEqual("frame-1", (await presentation.LoadAsync(PresentationConfigurationStore.FileKey(moved))).Pages.Single().FrameId);
        await history.DeleteAsync(moved, checkpoint.Id);
        using FileHistoryStore reopened = new(Path.Combine(temp.Path, "history")) { Catalog = catalog };
        Assert.HasCount(0, await reopened.LoadAsync(moved));
    }

    [TestMethod]
    public void InterruptedMoveIsRecoveredOnRestart()
    {
        using TemporaryDirectory temp = new(); var catalog = Create(temp.Path);
        string file = Drawing(catalog.RootPath); Guid id = catalog.RegisterFile(file).Id;
        string destination = Path.Combine(catalog.RootPath, "Moved.excalidraw");
        using (var db = new SqliteConnection("Pooling=False;Data Source=" + Path.Combine(temp.Path, "catalog.db")))
        {
            db.Open(); using var command = db.CreateCommand();
            command.CommandText = "INSERT INTO pending_moves VALUES('interrupted',$id,$source,$destination,NULL)";
            command.Parameters.AddWithValue("$id", id.ToString()); command.Parameters.AddWithValue("$source", file); command.Parameters.AddWithValue("$destination", destination); command.ExecuteNonQuery();
        }
        File.Move(file, destination);
        var reopened = Create(temp.Path);
        Assert.AreEqual(id, reopened.Find(destination)!.Id);
        Assert.IsNull(reopened.Find(file));
    }

    [TestMethod]
    public void UnsupportedOrCorruptDatabaseIsNeverReplaced()
    {
        using TemporaryDirectory temp = new(); string db = Path.Combine(temp.Path, "catalog.db");
        File.WriteAllText(db, "broken database"); byte[] before = File.ReadAllBytes(db);
        Assert.ThrowsExactly<SqliteException>(() => Create(temp.Path));
        CollectionAssert.AreEqual(before, File.ReadAllBytes(db)); File.Delete(db);
        using (var connection = new SqliteConnection("Pooling=False;Data Source=" + db))
        { connection.Open(); using var command = connection.CreateCommand(); command.CommandText = "PRAGMA user_version=999"; command.ExecuteNonQuery(); }
        Assert.ThrowsExactly<InvalidDataException>(() => Create(temp.Path));
    }

    [TestMethod]
    public void FailedMoveLeavesSourceAndIdentityIntact()
    {
        using TemporaryDirectory temp = new(); var catalog = Create(temp.Path);
        string file = Drawing(catalog.RootPath), destination = Path.Combine(catalog.RootPath, "Occupied.excalidraw");
        Guid id = catalog.RegisterFile(file).Id; File.WriteAllText(destination, "existing");
        Assert.ThrowsExactly<IOException>(() => catalog.Move(file, destination));
        Assert.AreEqual(id, catalog.Find(file)!.Id); Assert.IsTrue(File.Exists(file));
        Assert.AreEqual("existing", File.ReadAllText(destination));
        Assert.ThrowsExactly<InvalidOperationException>(() => catalog.Move(file, Path.Combine(temp.Path, "escape.excalidraw")));
    }

    [TestMethod]
    public async Task CreatedImportedAndRestoredCopiesAreRegisteredBeforeMetadataWrites()
    {
        using TemporaryDirectory temp = new(); var catalog = Create(temp.Path);
        DefaultLibraryDocumentService service = new(new AtomicFileDocumentStore(), Path.Combine(catalog.RootPath, "default"), catalog);
        var created = await service.CreateAsync();
        Guid id = catalog.Find(created.Path)!.Id;
        using PresentationConfigurationStore presentation = new(Path.Combine(temp.Path, "presentations.json")) { Catalog = catalog };
        await presentation.SaveAsync(PresentationConfigurationStore.FileKey(created.Path), new() { Pages = [new("frame")] });
        using LibraryBackupStore backups = new(catalog.RootPath, Path.Combine(temp.Path, "backups"), new AtomicFileDocumentStore(),
            path => presentation.ExportEntryAsync(path), (path, value) => presentation.ImportEntryAsync(path, value), catalog);
        var backup = await backups.CreateAsync();
        string restored = await backups.RestoreCopyAsync(backup, Path.GetRelativePath(catalog.RootPath, created.Path));
        Assert.AreNotEqual(id, catalog.Find(restored)!.Id);
        Assert.HasCount(1, (await presentation.LoadAsync(PresentationConfigurationStore.FileKey(restored))).Pages);
        string target = new LibraryWorkspaceService(catalog.RootPath, catalog).CreateGroup(catalog.RootPath, "Imported");
        var imports = await new LibraryWorkspaceService(catalog.RootPath, catalog).ImportAsync([created.Path], target);
        Assert.AreNotEqual(id, catalog.Find(imports.Single())!.Id);
    }

    [TestMethod]
    public async Task MovingBetweenManagedAndLinkedStoragePreservesAssociatedMetadata()
    {
        using TemporaryDirectory temp = new(); var catalog = Create(temp.Path);
        string managed = Drawing(catalog.RootPath); Guid id = catalog.RegisterFile(managed).Id;
        using FileHistoryStore history = new(Path.Combine(temp.Path, "history")) { Catalog = catalog };
        using PresentationConfigurationStore presentation = new(Path.Combine(temp.Path, "presentation.json")) { Catalog = catalog };
        var checkpoint = await history.RecordAsync(managed, ExcalidrawDocument.CreateEmpty());
        await presentation.SaveAsync(PresentationConfigurationStore.FileKey(managed), new() { Pages = [new("frame")] });
        string external = Path.Combine(temp.Path, "Linked.excalidraw"); File.Move(managed, external);
        await history.RelocateAsync(managed, external); await presentation.RelocateAsync(managed, external); catalog.Forget(managed);
        Assert.AreEqual(checkpoint.Id, (await history.LoadAsync(external)).Single().Id);
        Assert.HasCount(1, (await presentation.LoadAsync(PresentationConfigurationStore.FileKey(external))).Pages);
        File.Move(external, managed); Assert.AreNotEqual(id, catalog.RegisterFile(managed).Id);
        await history.RelocateAsync(external, managed); await presentation.RelocateAsync(external, managed);
        Assert.AreEqual(checkpoint.Id, (await history.LoadAsync(managed)).Single().Id);
        Assert.HasCount(1, (await presentation.LoadAsync(PresentationConfigurationStore.FileKey(managed))).Pages);
        Assert.HasCount(0, await history.LoadAsync(external));
    }

    [TestMethod]
    public void DelayedLegacyImportUsesOriginalIdentityAfterRenameAndPathReuse()
    {
        using TemporaryDirectory temp = new();
        string root = Path.Combine(temp.Path, "documents"); Directory.CreateDirectory(root);
        string old = Drawing(root);
        var catalog = Create(temp.Path);
        Guid original = catalog.Find(old)!.Id;
        string moved = new LibraryWorkspaceService(catalog.RootPath, catalog).RenameFile(old, "Renamed");
        Drawing(catalog.RootPath); catalog.RegisterFile(old);
        catalog.ImportMetadata("history-test", new Dictionary<string, byte[]> { [old] = [42] });
        Assert.AreEqual(original, catalog.ReadMetadata("history-test").Single().ItemId);
        Assert.AreEqual(moved, catalog.ReadMetadata("history-test").Single().Path);
    }

    [TestMethod]
    public async Task DefaultGroupNameAndCustomRanksBelongToCatalogAcrossRestart()
    {
        using TemporaryDirectory temp = new(); var catalog = Create(temp.Path);
        string defaultPath = Path.Combine(catalog.RootPath, "default"), file = Drawing(defaultPath);
        Guid groupId = catalog.Find(defaultPath)!.Id; catalog.RegisterFile(file);
        await using (PreferencesService preferences = new(Path.Combine(temp.Path, "preferences.json")) { Catalog = catalog })
        {
            await preferences.RenameDefaultGroupAsync("My drawings");
            preferences.SetCustomFileOrders([[file]]); await preferences.FlushAsync();
            string renamed = new LibraryWorkspaceService(catalog.RootPath, catalog).RenameFile(file, "Renamed");
            preferences.TransferFileRank(file, renamed, append: false);
            Assert.AreEqual(0L, preferences.GetFileRank(renamed));
        }
        catalog = Create(temp.Path);
        Assert.AreEqual(groupId, catalog.Find(defaultPath)!.Id);
        Assert.AreEqual("My drawings", catalog.Find(defaultPath)!.Name);
        Assert.AreEqual(0L, catalog.Find(Path.Combine(defaultPath, "Renamed.excalidraw"))!.Rank);
    }

    [TestMethod]
    public void CaseOnlyRenameAndMissingCatalogDoNotLoseIdentity()
    {
        using TemporaryDirectory temp = new(); var catalog = Create(temp.Path);
        string file = Drawing(catalog.RootPath); Guid id = catalog.RegisterFile(file).Id;
        string renamed = new LibraryWorkspaceService(catalog.RootPath, catalog).RenameFile(file, "drawing");
        Assert.AreEqual(id, catalog.Find(renamed)!.Id); Assert.AreEqual("drawing", catalog.Find(renamed)!.Name);
        File.Delete(Path.Combine(temp.Path, "catalog.db"));
        Assert.ThrowsExactly<IOException>(() => Create(temp.Path));
        Assert.IsTrue(File.Exists(renamed));
    }

    [TestMethod]
    public void CaseOnlyGroupRenameUpdatesTheFilesystemAndKeepsDrawingIdentities()
    {
        using TemporaryDirectory temp = new(); var catalog = Create(temp.Path);
        LibraryWorkspaceService workspace = new(catalog.RootPath, catalog);
        string folder = workspace.CreateGroup(catalog.RootPath, "Projects"), drawing = Drawing(folder);
        Guid groupId = catalog.Find(folder)!.Id, drawingId = catalog.RegisterFile(drawing).Id;
        catalog.ImportMetadata("test", new Dictionary<string, byte[]> { [drawing] = [1, 2] });

        string renamed = workspace.RenameGroup(folder, "projects");

        Assert.IsTrue(Directory.EnumerateDirectories(catalog.RootPath).Contains(renamed, StringComparer.Ordinal));
        var reopened = Create(temp.Path);
        Assert.AreEqual(groupId, reopened.Find(renamed)!.Id);
        Assert.AreEqual("projects", reopened.Find(renamed)!.Name);
        Assert.AreEqual(drawingId, reopened.Find(Path.Combine(renamed, Path.GetFileName(drawing)))!.Id);
        CollectionAssert.AreEqual(new byte[] { 1, 2 }, reopened.ReadMetadata("test").Single().Content);
    }

    [TestMethod]
    [DataRow("prepared", "Projects")]
    [DataRow("staged", "projects")]
    [DataRow("moved", "projects")]
    public void InterruptedCaseOnlyGroupRenameUsesTheActualFolderName(string stage, string expectedName)
    {
        using TemporaryDirectory temp = new(); var catalog = Create(temp.Path);
        string source = new LibraryWorkspaceService(catalog.RootPath, catalog).CreateGroup(catalog.RootPath, "Projects");
        string destination = Path.Combine(catalog.RootPath, "projects"), staging = Path.Combine(catalog.RootPath, ".library-move-test");
        Guid groupId = catalog.Find(source)!.Id, drawingId = catalog.RegisterFile(Drawing(source)).Id;
        using (var db = new SqliteConnection("Pooling=False;Data Source=" + catalog.DatabasePath))
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "INSERT INTO pending_moves VALUES('interrupted',$id,$source,$destination,$staging)";
            command.Parameters.AddWithValue("$id", groupId.ToString());
            command.Parameters.AddWithValue("$source", source);
            command.Parameters.AddWithValue("$destination", destination);
            command.Parameters.AddWithValue("$staging", staging);
            command.ExecuteNonQuery();
        }
        if (stage != "prepared") Directory.Move(source, staging);
        if (stage == "moved") Directory.Move(staging, destination);

        var reopened = Create(temp.Path);

        string expectedPath = Path.Combine(catalog.RootPath, expectedName);
        Assert.IsTrue(Directory.EnumerateDirectories(catalog.RootPath).Contains(expectedPath, StringComparer.Ordinal));
        Assert.IsFalse(Directory.Exists(staging));
        Assert.AreEqual(expectedName, reopened.Find(expectedPath)!.Name);
        Assert.AreEqual(groupId, reopened.Find(expectedPath)!.Id);
        Assert.AreEqual(drawingId, reopened.Find(Path.Combine(expectedPath, "Drawing.excalidraw"))!.Id);
    }

    [TestMethod]
    public void DeletedDescendantsDoNotPreventRenamingTheirFormerGroup()
    {
        using TemporaryDirectory temp = new(); var catalog = Create(temp.Path);
        LibraryWorkspaceService workspace = new(catalog.RootPath, catalog);
        string folder = workspace.CreateGroup(catalog.RootPath, "Ideas"), file = Drawing(folder);
        Guid groupId = catalog.Find(folder)!.Id, deleted = catalog.RegisterFile(file).Id;
        File.Delete(file); catalog.Forget(file);
        string renamed = workspace.RenameGroup(folder, "Work");
        Assert.AreEqual(groupId, catalog.Find(renamed)!.Id);
        Assert.AreEqual(LibraryItemState.Deleted, catalog.Find(deleted)!.State);
        Assert.AreEqual(groupId, Create(temp.Path).Find(renamed)!.Id);
    }

    [TestMethod]
    public async Task RecoveryKeyRotationIncludesEncryptedCatalogMetadataAndCheckpointHashes()
    {
        using TemporaryDirectory temp = new();
        string root = Path.Combine(temp.Path, "documents"), metadata = Path.Combine(temp.Path, "library"), historyPath = Path.Combine(temp.Path, "history");
        LibraryCatalog catalog = new(root, Path.Combine(metadata, "catalog.db")); catalog.Initialize();
        string file = Drawing(root); Guid id = catalog.RegisterFile(file).Id;
        using ProtectedDocumentStore documents = new(new AtomicFileDocumentStore());
        using FileHistoryStore history = new(historyPath) { Catalog = catalog };
        using PresentationConfigurationStore presentation = new(Path.Combine(temp.Path, "presentation.json")) { Catalog = catalog };
        history.DecodeSnapshot = (owner, bytes, snapshot) => documents.DecodeRelated(owner, bytes, "checkpoint", snapshot.ToString());
        presentation.DecodeConfiguration = documents.DecodePresentation;
        await history.RecordAsync(file, ExcalidrawDocument.CreateEmpty());
        await presentation.SaveAsync(PresentationConfigurationStore.FileKey(file), new() { Pages = [new("frame", SpeakerNotes: "private notes")] });
        string oldKey = LockedContentEnvelope.GenerateRecoveryKey(), nextKey = LockedContentEnvelope.GenerateRecoveryKey();
        await documents.LockAsync(file, oldKey, async (content, recovery) =>
        {
            await history.ProtectAsync(file, recovery);
            await presentation.ProtectAsync(file, recovery, content);
        });
        Assert.IsTrue(LockedContentEnvelope.IsLocked(catalog.ReadMetadata("presentation").Single().Content));
        byte[] before = File.ReadAllBytes(catalog.DatabasePath);
        Assert.IsFalse(System.Text.Encoding.UTF8.GetString(before).Contains("private notes", StringComparison.Ordinal));
        string journal = Path.Combine(temp.Path, "rotation");
        RecoveryKeyMigration migration = new(journal, new AtomicFileDocumentStore(), catalog);
        await migration.PrepareAsync([root, historyPath, metadata], oldKey, nextKey);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(catalog.DatabasePath));
        await Assert.ThrowsExactlyAsync<IOException>(() => new RecoveryKeyMigration(journal, new InterruptedWriter()).ResumeAsync([root, historyPath, metadata]));
        Assert.IsTrue(migration.IsPending);
        await migration.ResumeAsync([root, historyPath, metadata]);
        await documents.UnlockAsync(file, nextKey);
        var checkpoint = (await history.LoadAsync(file)).Single();
        _ = await history.ReadDocumentAsync(file, checkpoint);
        Assert.AreEqual("private notes", (await presentation.LoadAsync(PresentationConfigurationStore.FileKey(file))).Pages.Single().SpeakerNotes);
        Assert.AreEqual(id, catalog.Find(file)!.Id);
    }

    private sealed class InterruptedWriter : IAtomicDocumentStore
    {
        private int writes;
        public Task WriteAsync(string path, ReadOnlyMemory<byte> bytes, CancellationToken token = default) =>
            writes++ == 0 ? new AtomicFileDocumentStore().WriteAsync(path, bytes, token) : throw new IOException("Interrupted");
    }

    private static LibraryCatalog Create(string temp)
    { LibraryCatalog catalog = new(Path.Combine(temp, "documents"), Path.Combine(temp, "catalog.db")); catalog.Initialize(); return catalog; }
    private static string Drawing(string folder)
    { string file = Path.Combine(folder, "Drawing.excalidraw"); File.WriteAllText(file, ExcalidrawDocument.CreateEmpty().ToJson()); return file; }
    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ExcalidrawZ-catalog-" + Guid.NewGuid().ToString("N"));
        public TemporaryDirectory() => Directory.CreateDirectory(Path);
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
