using System.Text.Json;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Storage.Documents;
using ExcalidrawZ.Storage.Preferences;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Storage.Tests;

[TestClass]
public sealed class PreferencesServiceTests
{
    [TestMethod]
    public async Task ViewerOptionsPersistWithoutChangingLegacyDefaultsAndNormalizeInvalidColors()
    {
        await using (PreferencesService service = new(SettingsPath))
        {
            Assert.IsTrue(service.Preferences.ViewerFollowsCamera);
            Assert.IsTrue(service.Preferences.ViewerPointerVisible);
            Assert.AreEqual("#ffa8a8", service.Preferences.ViewerPointerColor);
            service.Preferences.ViewerFollowsCamera = false;
            service.Preferences.ViewerPointerVisible = false;
            service.Preferences.ViewerPointerColor = "#A8E2FF";
            await service.SaveAsync();
        }
        await using (PreferencesService restored = new(SettingsPath))
        {
            Assert.IsFalse(restored.Preferences.ViewerFollowsCamera);
            Assert.IsFalse(restored.Preferences.ViewerPointerVisible);
            Assert.AreEqual("#a8e2ff", restored.Preferences.ViewerPointerColor);
            restored.Preferences.ViewerPointerColor = "red;display:none";
            restored.Preferences.Normalize();
            Assert.AreEqual("#ffa8a8", restored.Preferences.ViewerPointerColor);
        }
    }

    private string directory = null!;
    private string SettingsPath => Path.Combine(directory, "settings.json");

    [TestInitialize]
    public void Initialize()
    {
        directory = Path.Combine(Path.GetTempPath(), $"ExcalidrawZ.PreferencesService.Tests.{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
    }

    [TestCleanup]
    public void Cleanup() => Directory.Delete(directory, recursive: true);

    [TestMethod]
    public async Task WhatsNewRemembersDismissedBuildsAndShowsForNewerVersions()
    {
        await File.WriteAllTextAsync(SettingsPath, """{"CanvasTheme":"dark"}""");
        Version previous = new(0, 1, 8, 0);
        Version dismissed = new(0, 1, 9, 0);
        Version next = new(0, 1, 10, 0);
        await using (PreferencesService service = new(SettingsPath))
        {
            Assert.IsTrue(service.ShouldShowWhatsNew(dismissed));
            await service.AcknowledgeWhatsNewAsync(dismissed);
            await service.AcknowledgeWhatsNewAsync(previous);
        }

        await using PreferencesService restarted = new(SettingsPath);
        Assert.IsFalse(restarted.ShouldShowWhatsNew(previous));
        Assert.IsFalse(restarted.ShouldShowWhatsNew(dismissed));
        Assert.IsTrue(restarted.ShouldShowWhatsNew(next));
        Assert.AreEqual("dark", restarted.Preferences.CanvasTheme);
    }

    [TestMethod]
    public async Task DefaultGroupRenamePersistsWithoutMovingDrawingsOrChangingTheDefaultDestination()
    {
        string defaultPath = Path.Combine(directory, "documents", "default");
        DefaultLibraryDocumentService drawings = new(new AtomicFileDocumentStore(), defaultPath);
        CreatedLibraryDocument first = await drawings.CreateAsync();
        await using (PreferencesService service = new(SettingsPath))
        {
            service.Preferences.FileRanks[first.Path] = 3;
            await service.RenameDefaultGroupAsync("  Windows Dev  ");
        }
        await using PreferencesService restarted = new(SettingsPath);
        Assert.AreEqual("Windows Dev", restarted.Preferences.DefaultGroupName);
        Assert.AreEqual(3, restarted.Preferences.FileRanks[first.Path]);
        Assert.IsTrue(File.Exists(first.Path));
        CreatedLibraryDocument second = await drawings.CreateAsync();
        Assert.AreEqual(defaultPath, Path.GetDirectoryName(second.Path));
        Assert.IsFalse(Directory.Exists(Path.Combine(directory, "documents", "Windows Dev")));
        Assert.AreEqual("Windows Dev", LibraryGroupDisplayNames.GroupName(defaultPath, defaultPath, restarted.Preferences.DefaultGroupName));
    }

    [TestMethod]
    public async Task DefaultGroupRenameRollsBackOnWriteFailureAndCanBeRetried()
    {
        ControlledWriter writer = new() { FailNext = true };
        await using PreferencesService service = new(SettingsPath, writer);
        int changes = 0;
        service.Changed += (_, _) => changes++;
        await Assert.ThrowsExactlyAsync<IOException>(() => service.RenameDefaultGroupAsync("My drawings"));
        Assert.AreEqual("default", service.Preferences.DefaultGroupName);
        Assert.AreEqual(0, changes);
        await service.RenameDefaultGroupAsync("My drawings");
        Assert.AreEqual("My drawings", service.Preferences.DefaultGroupName);
        Assert.AreEqual(1, changes);
        Assert.IsNull(service.ErrorMessage);
        Assert.AreEqual("My drawings", writer.Snapshots[^1].GetProperty("DefaultGroupName").GetString());
    }

    [TestMethod]
    public async Task InvalidDefaultGroupNamesDoNotWriteOrReplaceThePreviousName()
    {
        ControlledWriter writer = new();
        await using PreferencesService service = new(SettingsPath, writer);
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => service.RenameDefaultGroupAsync(" ../Other "));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => service.RenameDefaultGroupAsync(" "));
        await service.RenameDefaultGroupAsync("default");
        Assert.HasCount(0, writer.Snapshots);
        Assert.AreEqual("default", service.Preferences.DefaultGroupName);
    }

    [TestMethod]
    public async Task ChangesNotifyOnlyAfterPersistenceAndRapidEditsKeepTheirOwnSnapshots()
    {
        ControlledWriter writer = new() { HoldWrites = true };
        await using PreferencesService service = new(SettingsPath, writer);
        int changes = 0;
        service.Changed += (_, _) => changes++;
        service.Preferences.CanvasTheme = "dark";
        Task first = service.SaveAsync();
        await writer.Started.Task;
        service.Preferences.CanvasTheme = "light";
        Task last = service.SaveAsync();

        Assert.AreEqual(0, changes);
        Assert.IsFalse(last.IsCompleted);
        writer.Release.TrySetResult();
        await Task.WhenAll(first, last);
        Assert.AreEqual(2, changes);
        Assert.AreEqual("dark", writer.Snapshots[0].GetProperty("CanvasTheme").GetString());
        Assert.AreEqual("light", writer.Snapshots[1].GetProperty("CanvasTheme").GetString());
        Assert.IsNull(service.ErrorMessage);
    }

    [TestMethod]
    public async Task RankOperationsPreserveRenameOrderAndRespectFolderBoundaries()
    {
        await using PreferencesService service = new(SettingsPath);
        string folder = Path.Combine(directory, "Folder");
        string sibling = Path.Combine(directory, "Folder-other", "Other.excalidraw");
        string first = Path.Combine(folder, "First.excalidraw");
        string second = Path.Combine(folder, "Second.excalidraw");
        string renamed = Path.Combine(folder, "Renamed.excalidraw");
        service.SetCustomFileOrders([[first, second], [sibling]]);
        service.TransferFileRank(second, renamed, append: false);
        string movedFolder = Path.Combine(directory, "Moved");
        service.TransferFileRanksUnder(folder, movedFolder);
        Assert.AreEqual(1L, service.Preferences.FileRanks[Path.Combine(movedFolder, "Renamed.excalidraw")]);
        Assert.IsFalse(service.Preferences.FileRanks.ContainsKey(second));
        service.RemoveFileRanksUnder(movedFolder);
        await service.FlushAsync();

        using AppPreferencesStore restored = new(SettingsPath);
        Assert.AreEqual("rank", restored.Load().FileSortField);
        CollectionAssert.AreEquivalent(new[] { sibling }, restored.Load().FileRanks.Keys.ToArray());
    }

    [TestMethod]
    public async Task InvalidSavedSettingsStayIntactWhenEditingFallbackDefaults()
    {
        await File.WriteAllTextAsync(SettingsPath, "{broken");
        ControlledWriter writer = new();
        await using PreferencesService service = new(SettingsPath, writer);
        Assert.IsNotNull(service.ErrorMessage);
        int changes = 0;
        service.Changed += (_, _) => changes++;
        service.SetFileSortField("name");
        await service.FlushAsync();

        Assert.AreEqual("{broken", await File.ReadAllTextAsync(SettingsPath));
        Assert.HasCount(0, writer.Snapshots);
        Assert.AreEqual(0, changes);
        StringAssert.Contains(service.ErrorMessage!, "could not be read");
    }

    [TestMethod]
    public async Task FailedWritesReportTheSameErrorAndASuccessfulRetryClearsIt()
    {
        ControlledWriter writer = new() { FailNext = true };
        await using PreferencesService service = new(SettingsPath, writer);
        int changes = 0;
        service.Changed += (_, _) => changes++;
        await service.SaveAsync();
        Assert.AreEqual(0, changes);
        StringAssert.Contains(service.ErrorMessage!, "Settings could not be saved: simulated failure");
        await service.SaveAsync();
        Assert.AreEqual(1, changes);
        Assert.IsNull(service.ErrorMessage);
    }

    [TestMethod]
    public async Task UnchangedCommandsDoNotWriteOrNotify()
    {
        ControlledWriter writer = new();
        await using PreferencesService service = new(SettingsPath, writer);
        service.SetFileSortField(service.Preferences.FileSortField);
        service.SetTrailingSidebarWidth(service.Preferences.TrailingSidebarWidth);
        service.TransferFileRank(Path.Combine(directory, "missing"), Path.Combine(directory, "renamed"), append: false);
        service.RemoveFileRanksUnder(directory);
        await service.FlushAsync();
        Assert.HasCount(0, writer.Snapshots);
    }

    [TestMethod]
    public async Task DisposalWaitsForTheLatestWriteAndStopsUiNotifications()
    {
        ControlledWriter writer = new() { HoldWrites = true };
        PreferencesService service = new(SettingsPath, writer);
        int changes = 0;
        service.Changed += (_, _) => changes++;
        service.SetFileSortField("name");
        await writer.Started.Task;
        service.SetTrailingSidebarWidth(390);
        Task closing = service.DisposeAsync().AsTask();
        Assert.IsFalse(closing.IsCompleted);
        writer.Release.TrySetResult();
        await closing;
        Assert.AreEqual(0, changes);
        Assert.HasCount(2, writer.Snapshots);
        Assert.AreEqual(390, writer.Snapshots[1].GetProperty("TrailingSidebarWidth").GetDouble());
    }

    private sealed class ControlledWriter : IAtomicDocumentStore
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<JsonElement> Snapshots { get; } = [];
        public bool HoldWrites { get; init; }
        public bool FailNext { get; set; }

        public async Task WriteAsync(string destinationPath, ReadOnlyMemory<byte> content, CancellationToken cancellationToken = default)
        {
            Snapshots.Add(JsonSerializer.Deserialize<JsonElement>(content.Span));
            Started.TrySetResult();
            if (HoldWrites) await Release.Task.WaitAsync(cancellationToken);
            if (FailNext)
            {
                FailNext = false;
                throw new IOException("simulated failure");
            }
        }
    }
}
