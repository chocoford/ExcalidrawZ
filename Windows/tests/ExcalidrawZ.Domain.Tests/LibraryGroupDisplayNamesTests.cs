using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Domain.Preferences;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Domain.Tests;

[TestClass]
public sealed class LibraryGroupDisplayNamesTests
{
    [TestMethod]
    public void DefaultIdentityHasItsOwnNameWhileOrdinaryAndNestedFoldersKeepTheirNames()
    {
        string root = Path.Combine(Path.GetTempPath(), "ExcalidrawZ.GroupNames", "documents");
        string defaultPath = Path.Combine(root, "default");
        Assert.AreEqual("Windows Dev", LibraryGroupDisplayNames.GroupName(defaultPath, defaultPath, "Windows Dev"));
        Assert.AreEqual("Notes", LibraryGroupDisplayNames.GroupName(Path.Combine(defaultPath, "Notes"), defaultPath, "Windows Dev"));
        Assert.AreEqual("default-other", LibraryGroupDisplayNames.GroupName(Path.Combine(root, "default-other"), defaultPath, "Windows Dev"));
        Assert.AreEqual("Windows Dev / Notes", LibraryGroupDisplayNames.Location(root, Path.Combine(defaultPath, "Notes"), defaultPath, "Windows Dev"));
        Assert.AreEqual("default-other / Notes", LibraryGroupDisplayNames.Location(root, Path.Combine(root, "default-other", "Notes"), defaultPath, "Windows Dev"));
        Assert.AreEqual("/", LibraryGroupDisplayNames.Location(root, root, defaultPath, "Windows Dev"));
    }

    [TestMethod]
    public void LegacyAndInvalidPreferencesRetainDefaultName()
    {
        AppPreferences preferences = new();
        preferences.Normalize();
        Assert.AreEqual("default", preferences.DefaultGroupName);
        preferences.DefaultGroupName = " ../Other "; preferences.Normalize();
        Assert.AreEqual("default", preferences.DefaultGroupName);
        preferences.DefaultGroupName = "  我的画布  "; preferences.Normalize();
        Assert.AreEqual("我的画布", preferences.DefaultGroupName);
    }
}
