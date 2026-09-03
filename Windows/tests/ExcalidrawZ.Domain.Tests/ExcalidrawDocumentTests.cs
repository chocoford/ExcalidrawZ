using System.Text.Json;
using ExcalidrawZ.Domain.Documents;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Domain.Tests;

[TestClass]
public sealed class ExcalidrawDocumentTests
{
    [TestMethod]
    public void CreateEmptyMatchesTheSharedTemplateShape()
    {
        ExcalidrawDocument document = ExcalidrawDocument.CreateEmpty();

        Assert.AreEqual("excalidraw", document.Root.GetProperty("type").GetString());
        Assert.AreEqual(2, document.Root.GetProperty("version").GetInt32());
        Assert.AreEqual(0, document.Root.GetProperty("elements").GetArrayLength());
        Assert.AreEqual(
            "#ffffff",
            document.Root.GetProperty("appState").GetProperty("viewBackgroundColor").GetString());
        Assert.AreEqual(0, document.Root.GetProperty("files").EnumerateObject().Count());
    }

    [TestMethod]
    public void ParsePreservesUnknownProperties()
    {
        const string Json = """
            {
              "type": "excalidraw",
              "elements": [],
              "appState": {},
              "files": {},
              "futureProperty": { "enabled": true }
            }
            """;

        ExcalidrawDocument document = ExcalidrawDocument.Parse(Json);

        Assert.IsTrue(document.Root.TryGetProperty("futureProperty", out JsonElement futureProperty));
        Assert.IsTrue(futureProperty.GetProperty("enabled").GetBoolean());
    }

    [TestMethod]
    public void ParseRejectsArrayRoot()
    {
        Assert.ThrowsExactly<JsonException>(() => ExcalidrawDocument.Parse("[]"));
    }

    [TestMethod]
    public void ParseRejectsInvalidKnownPropertyKind()
    {
        const string Json = """{ "type": "excalidraw", "elements": {} }""";

        Assert.ThrowsExactly<JsonException>(() => ExcalidrawDocument.Parse(Json));
    }

    [TestMethod]
    public void WithSceneSnapshotPreservesMetadataAndReplacesFiles()
    {
        const string OriginalJson = """
            {
              "type": "excalidraw",
              "version": 2,
              "futureProperty": { "enabled": true },
              "elements": [],
              "appState": {},
              "files": {}
            }
            """;
        using JsonDocument snapshot = JsonDocument.Parse("""
            {
              "elements": [{ "id": "shape-1" }],
              "appState": { "theme": "dark" },
              "files": { "image-1": { "dataURL": "data:image/png;base64,eA==" } }
            }
            """);

        ExcalidrawDocument merged = ExcalidrawDocument
            .Parse(OriginalJson)
            .WithSceneSnapshot(snapshot.RootElement);

        Assert.IsTrue(merged.Root.GetProperty("futureProperty").GetProperty("enabled").GetBoolean());
        Assert.AreEqual("shape-1", merged.Root.GetProperty("elements")[0].GetProperty("id").GetString());
        Assert.IsTrue(merged.Root.GetProperty("files").TryGetProperty("image-1", out _));
    }

    [TestMethod]
    public void WithAppStateDoesNotReplaceElementsOrFiles()
    {
        ExcalidrawDocument original = ExcalidrawDocument.Parse("""
            {
              "elements": [{ "id": "shape-1" }],
              "appState": { "theme": "light" },
              "files": { "image-1": { "dataURL": "data:image/png;base64,eA==" } }
            }
            """);
        using JsonDocument appState = JsonDocument.Parse("""{ "theme": "dark" }""");

        ExcalidrawDocument merged = original.WithAppState(appState.RootElement);

        Assert.AreEqual("shape-1", merged.Root.GetProperty("elements")[0].GetProperty("id").GetString());
        Assert.IsTrue(merged.Root.GetProperty("files").TryGetProperty("image-1", out _));
        Assert.AreEqual("dark", merged.Root.GetProperty("appState").GetProperty("theme").GetString());
    }
}
