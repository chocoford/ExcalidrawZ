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
}
