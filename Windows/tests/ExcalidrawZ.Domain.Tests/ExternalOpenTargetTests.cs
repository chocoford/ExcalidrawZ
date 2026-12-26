using ExcalidrawZ.Domain.Collaboration;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Domain.Preferences;

namespace ExcalidrawZ.Domain.Tests;

[TestClass]
public sealed class ExternalOpenTargetTests
{
    [TestMethod]
    [DataRow("drawing.EXCALIDRAW", ExternalOpenKind.Drawing)]
    [DataRow("图形 library.excalidrawlib", ExternalOpenKind.Library)]
    [DataRow("image.excalidraw.png", ExternalOpenKind.Image)]
    [DataRow("图.svg", ExternalOpenKind.Image)]
    public void FileAndEscapedFileUriHaveTheSameDestination(string name, ExternalOpenKind kind)
    {
        string path = Path.Combine(Path.GetTempPath(), "External open", name);
        Assert.AreEqual(new ExternalOpenTarget(kind, path), ExternalOpenTarget.Parse(path));
        Assert.AreEqual(new ExternalOpenTarget(kind, path), ExternalOpenTarget.Parse(new Uri(path).AbsoluteUri));
    }

    [TestMethod]
    public void InvitationsNeverEnterTheDocumentOrAuthenticationRoute()
    {
        var invitation = CollaborationRoomLink.Create("你好");
        Assert.AreEqual(ExternalOpenKind.Collaboration, ExternalOpenTarget.Parse(invitation.InvitationUrl)!.Kind);
        Assert.AreEqual(ExternalOpenKind.Collaboration, ExternalOpenTarget.Parse(invitation.AppInvitationUrl)!.Kind);
        Assert.IsTrue(CollaborationRoomLink.TryParse(invitation.AppInvitationUrl, out var native));
        Assert.AreEqual(invitation, native);
        foreach (string invalid in new[] { "excalidrawz-auth://oauth/ai?code=example", "msal123://auth?code=example",
            "https://example.com/#room=" + invitation.RoomId, "excalidrawz://entity?objectURI=example", "not-a-file.exe", "https://excalidraw.com.evil.test/#room=" + invitation.RoomId })
            Assert.IsNull(ExternalOpenTarget.Parse(invalid));
    }

    [TestMethod]
    public void ActivationDeduplicationFoldsWindowsPathsAndPreservesInvitationCase()
    {
        var file = new ExternalOpenTarget(ExternalOpenKind.Drawing, Path.Combine(Path.GetTempPath(), "Drawing.excalidraw"));
        Assert.IsTrue(file.HasSameDestination(file with { Value = file.Value.ToUpperInvariant() }));
        var room = new ExternalOpenTarget(ExternalOpenKind.Collaboration, "https://excalidraw.com/#room=CaseSensitive");
        Assert.IsFalse(room.HasSameDestination(room with { Value = room.Value.ToLowerInvariant() }));
    }

    [TestMethod]
    public void ManagedAnnotationDestinationFollowsIdentityAcrossRenameAndDoesNotSelectAReplacement()
    {
        string oldPath = Path.Combine(Path.GetTempPath(), "Old.excalidraw"), newPath = Path.Combine(Path.GetTempPath(), "Renamed.excalidraw");
        Guid id = Guid.NewGuid(); ScreenAnnotationPreferences preferences = new(); preferences.SelectFile(oldPath);
        preferences.ResolveManagedFiles(path => path == oldPath ? id : null, _ => oldPath);
        var restored = System.Text.Json.JsonSerializer.Deserialize<ScreenAnnotationPreferences>(System.Text.Json.JsonSerializer.Serialize(preferences))!;
        restored.ResolveManagedFiles(path => path == newPath ? id : null, value => value == id ? newPath : null);
        Assert.AreEqual(newPath, restored.FilePath); Assert.AreEqual(newPath, restored.RecentFiles.Single());
        restored.ResolveManagedFiles(_ => Guid.NewGuid(), _ => null);
        Assert.IsNull(restored.FilePath); Assert.AreEqual("my-files", restored.Destination); Assert.AreEqual(0, restored.RecentFiles.Count);
    }

    [TestMethod]
    public void AnnotationTargetsKeepIndependentClipboardPreferencesAndFiveRecentFiles()
    {
        ScreenAnnotationPreferences preferences = new();
        preferences.SelectDestination("clipboard"); preferences.Format = "jpeg"; preferences.Quality = "compact";
        string last = "";
        for (int i = 0; i < 7; i++)
        { last = Path.Combine(Path.GetTempPath(), $"Annotation {i}.excalidraw"); preferences.SelectFile(last); }
        Assert.AreEqual("file", preferences.Destination); Assert.AreEqual("raw", preferences.Format);
        Assert.AreEqual(5, preferences.RecentFiles.Count); Assert.AreEqual(last, preferences.RecentFiles[0]);
        preferences.SelectFile(last.ToUpperInvariant()); Assert.AreEqual(5, preferences.RecentFiles.Count);
        preferences.SelectDestination("clipboard"); Assert.AreEqual("jpeg", preferences.Format); Assert.AreEqual("compact", preferences.Quality);
        preferences.SelectDestination("my-files"); Assert.AreEqual("raw", preferences.Format);
        var copy = preferences.Copy(); copy.RecentFiles.Clear(); Assert.AreEqual(5, preferences.RecentFiles.Count);
    }
}
