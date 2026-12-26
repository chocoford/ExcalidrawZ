using ExcalidrawZ.Domain.Documents;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Domain.Tests;

[TestClass]
public sealed class FileHistoryCheckpointTests
{
    private static FileHistoryCheckpoint Checkpoint(FileCheckpointSource source = FileCheckpointSource.User, string? description = null) =>
        new(Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow, "Drawing", source, description, 1, 1, new string('A', 64));

    [TestMethod]
    public void UpdatesDoNotExtendTheTenMinuteWindow()
    {
        FileHistoryWindow window = new();
        var first = Checkpoint();
        Assert.IsNull(window.CheckpointToUpdate(first.UpdatedAt));
        window.Commit(first);
        window.Commit(first with { UpdatedAt = first.UpdatedAt.AddMinutes(9) });
        Assert.AreEqual(first.Id, window.CheckpointToUpdate(first.UpdatedAt.AddMinutes(9.9)));
        Assert.IsNull(window.CheckpointToUpdate(first.UpdatedAt.AddMinutes(10)));
        var next = Checkpoint() with { UpdatedAt = first.UpdatedAt.AddMinutes(10) };
        window.Commit(next);
        Assert.AreEqual(next.Id, window.CheckpointToUpdate(first.UpdatedAt.AddMinutes(19)));
        window.Reset();
        Assert.IsNull(window.CheckpointToUpdate(next.UpdatedAt));
    }

    [TestMethod]
    public void TitlesMatchMacCheckpointSources()
    {
        Assert.AreEqual("Regular checkpoint", Checkpoint().DisplayTitle);
        Assert.AreEqual("Regular checkpoint", Checkpoint(FileCheckpointSource.AiPre).DisplayTitle);
        Assert.AreEqual("Regular checkpoint", Checkpoint(FileCheckpointSource.McpPre).DisplayTitle);
        Assert.AreEqual("AI checkpoint", Checkpoint(FileCheckpointSource.AiPost).DisplayTitle);
        Assert.AreEqual("MCP checkpoint", Checkpoint(FileCheckpointSource.McpPost).DisplayTitle);
        Assert.AreEqual("Restore checkpoint", Checkpoint(FileCheckpointSource.RestorePost).DisplayTitle);
        Assert.AreEqual("Named checkpoint", Checkpoint(description: " Named checkpoint ").DisplayTitle);
    }

    [TestMethod]
    public void CameraThemeSelectionAndToolChangesDoNotCaptureHistory()
    {
        var before = ExcalidrawDocument.Parse("""{"elements":[{"id":"a"}],"files":{},"appState":{"viewBackgroundColor":"#fff","zoom":{"value":1},"scrollX":0,"theme":"light"}}""");
        var after = ExcalidrawDocument.Parse("""{"elements":[{"id":"a"}],"files":{},"appState":{"viewBackgroundColor":"#fff","zoom":{"value":2},"scrollX":50,"theme":"dark","selectedElementIds":{"a":true},"activeTool":{"type":"rectangle"}}}""");
        Assert.IsFalse(FileHistoryCheckpoint.HasDrawingChanged(before, after));
    }

    [TestMethod]
    public void ContentImagesAndBackgroundChangesCaptureHistory()
    {
        var before = ExcalidrawDocument.Parse("""{"elements":[{"id":"a"}],"files":{},"appState":{"viewBackgroundColor":"#fff"}}""");
        var deleted = ExcalidrawDocument.Parse("""{"elements":[{"id":"a","isDeleted":true}],"files":{},"appState":{"viewBackgroundColor":"#fff"}}""");
        var image = ExcalidrawDocument.Parse("""{"elements":[{"id":"a"}],"files":{"image":{"dataURL":"data:image/png;base64,eA=="}},"appState":{"viewBackgroundColor":"#fff"}}""");
        var background = ExcalidrawDocument.Parse("""{"elements":[{"id":"a"}],"files":{},"appState":{"viewBackgroundColor":"#000"}}""");
        Assert.IsTrue(FileHistoryCheckpoint.HasDrawingChanged(before, deleted));
        Assert.IsTrue(FileHistoryCheckpoint.HasDrawingChanged(before, image));
        Assert.IsTrue(FileHistoryCheckpoint.HasDrawingChanged(before, background));
    }

    [TestMethod]
    public void ObjectPropertyOrderAndUnknownMetadataDoNotCaptureHistory()
    {
        var before = ExcalidrawDocument.Parse("""{"elements":[{"id":"a","x":1}],"files":{}}""");
        var after = ExcalidrawDocument.Parse("""{"elements":[{"x":1,"id":"a"}],"files":{},"futureMetadata":true}""");
        Assert.IsFalse(FileHistoryCheckpoint.HasDrawingChanged(before, after));
    }
}
