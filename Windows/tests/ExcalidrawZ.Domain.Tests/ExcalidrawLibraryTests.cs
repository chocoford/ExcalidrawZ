using System.Text.Json;
using System.Text.Json.Nodes;
using ExcalidrawZ.Domain.Libraries;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Domain.Tests;

[TestClass]
public sealed class ExcalidrawLibraryTests
{
    private const string Element = """{"id":"shape","type":"rectangle","x":10,"y":20,"width":40,"height":50,"customData":{"future":true}}""";

    [TestMethod]
    public void VersionTwoPreservesUnknownDocumentItemAndElementFields()
    {
        string json = $$"""{"type":"excalidrawlib","version":2,"future":"keep","libraryItems":[{"id":"item","name":"Button","status":"published","created":123,"futureItem":17,"elements":[{{Element}}]}]}""";
        var library = ExcalidrawLibraryDocument.Parse(json);
        var restored = ExcalidrawLibraryDocument.Parse(library.ToJson());
        Assert.AreEqual("Button", restored.Items[0].Name);
        Assert.AreEqual("keep", restored.Root.GetProperty("future").GetString());
        Assert.AreEqual(17, restored.Items[0].Root.GetProperty("futureItem").GetInt32());
        Assert.IsTrue(restored.Items[0].Elements[0].GetProperty("customData").GetProperty("future").GetBoolean());
    }

    [TestMethod]
    public void LegacyLibrariesConvertWithStableIdsForRepeatedImport()
    {
        string json = $$"""{"type":"excalidrawlib","version":1,"library":[[{{Element}}],[{{Element}}]]}""";
        var first = ExcalidrawLibraryDocument.Parse(json);
        var second = ExcalidrawLibraryDocument.Parse(json);
        Assert.AreEqual(2, first.Root.GetProperty("version").GetInt32());
        Assert.AreEqual(first.Items[0].Id, second.Items[0].Id);
        Assert.AreNotEqual(first.Items[0].Id, first.Items[1].Id);
        Assert.AreEqual("Untitled", first.Items[0].Name);
    }

    [TestMethod]
    [DataRow("[]")]
    [DataRow("{\"type\":3,\"version\":2}")]
    [DataRow("{\"type\":\"excalidrawlib\",\"version\":3}")]
    [DataRow("{\"type\":\"excalidrawlib\",\"version\":2,\"libraryItems\":[{\"elements\":[]}]}")]
    [DataRow("{\"type\":\"excalidrawlib\",\"version\":2,\"libraryItems\":[{\"elements\":[{}]}]}")]
    public void RejectsMalformedLibraries(string json) =>
        Assert.ThrowsExactly<JsonException>(() => ExcalidrawLibraryDocument.Parse(json));

    [TestMethod]
    public void DuplicateItemIdsAndMalformedNamesAreRejected()
    {
        string json = $$"""{"type":"excalidrawlib","version":2,"libraryItems":[{"id":"same","elements":[{{Element}}]},{"id":"same","elements":[{{Element}}]}]}""";
        Assert.ThrowsExactly<JsonException>(() => ExcalidrawLibraryDocument.Parse(json));
        JsonObject root = JsonNode.Parse(json)!.AsObject();
        root["libraryItems"]!.AsArray().RemoveAt(1);
        root["libraryItems"]![0]!["name"] = 42;
        Assert.ThrowsExactly<JsonException>(() => ExcalidrawLibraryDocument.Parse(root.ToJsonString()));
    }

    [TestMethod]
    public void RemovingItemsPreservesDocumentMetadataAndCombinesEmbeddedFiles()
    {
        var library = ExcalidrawLibraryDocument.Parse("""{"type":"excalidrawlib","version":2,"future":true,"libraryItems":[],"files":{"first":{"dataURL":"data:image/png;base64,aA=="}}}""");
        var additional = JsonSerializer.SerializeToElement(new { second = new { dataURL = "data:image/png;base64,eA==" } });
        var updated = library.WithItems([], additional);
        Assert.IsTrue(updated.Root.GetProperty("future").GetBoolean());
        Assert.AreEqual(2, updated.Root.GetProperty("files").EnumerateObject().Count());
        var conflicting = JsonSerializer.SerializeToElement(new { first = new { dataURL = "different" } });
        Assert.ThrowsExactly<JsonException>(() => updated.WithItems([], conflicting));
        var withoutFiles = ExcalidrawLibraryDocument.Parse("""{"type":"excalidrawlib","version":2,"libraryItems":[],"files":null}""");
        Assert.IsFalse(withoutFiles.Root.TryGetProperty("files", out _));
    }

    [TestMethod]
    [DataRow("?addLibrary=", "https://raw.githubusercontent.com/excalidraw/libraries/main/example.excalidrawlib")]
    [DataRow("#addLibrary=", "https://libraries.excalidraw.com/libraries/example.excalidrawlib")]
    public void CatalogLinksSupportQueryAndFragment(string parameter, string download)
    {
        Assert.AreEqual(new Uri(download), LibraryCatalogLink.GetLibraryUri("https://excalidraw.com/" + parameter + Uri.EscapeDataString(download)));
    }

    [TestMethod]
    [DataRow("https://excalidraw.com.evil.example/?addLibrary=https%3A%2F%2Fexample.com%2Flib")]
    [DataRow("https://excalidraw.com/#addLibrary=javascript%3Aalert(1)")]
    [DataRow("https://excalidraw.com/#addLibrary=https%3A%2F%2F127.0.0.1%2Flib")]
    [DataRow("https://excalidraw.com/#addLibrary=https%3A%2F%2F192.168.1.2%2Flib")]
    [DataRow("https://excalidraw.com/#addLibrary=https%3A%2F%2Fuser%3Apass%40example.com%2Flib")]
    public void CatalogLinksRejectUntrustedOriginsAndUnsafeDownloads(string navigation) => Assert.IsNull(LibraryCatalogLink.GetLibraryUri(navigation));

    [TestMethod]
    [DataRow("https://libraries.excalidraw.com/libraries/jumpingrivers/r.excalidrawlib")]
    [DataRow("https://libraries.excalidraw.com/libraries/jumpingrivers/r.excalidrawlib?v=123#preview")]
    public void CatalogDownloadsUseTheSameFileInTheOfficialRepository(string source)
    {
        Assert.AreEqual(new Uri("https://raw.githubusercontent.com/excalidraw/excalidraw-libraries/main/libraries/jumpingrivers/r.excalidrawlib"),
            LibraryCatalogLink.GetDirectDownloadUri(new Uri(source)));
    }

    [TestMethod]
    public void CatalogDownloadPathPreservesEscapedCharactersAndCase()
    {
        Assert.AreEqual(new Uri("https://raw.githubusercontent.com/excalidraw/excalidraw-libraries/main/libraries/Author/My%20Icons.excalidrawlib"),
            LibraryCatalogLink.GetDirectDownloadUri(new Uri("https://libraries.excalidraw.com/libraries/Author/My%20Icons.excalidrawlib")));
    }

    [TestMethod]
    [DataRow("https://example.com/libraries/icons.excalidrawlib?token=abc")]
    [DataRow("https://libraries.excalidraw.com.evil.example/libraries/icons.excalidrawlib")]
    [DataRow("https://raw.githubusercontent.com/excalidraw/excalidraw-libraries/main/libraries/icons.excalidrawlib")]
    [DataRow("https://libraries.excalidraw.com/libraries.json")]
    public void NonCatalogDownloadsKeepTheirOriginalUrl(string source)
    {
        Uri uri = new(source);
        Assert.AreEqual(uri, LibraryCatalogLink.GetDirectDownloadUri(uri));
    }

    [TestMethod]
    [DataRow("https://libraries.excalidraw.com/libraries/author/%2F..%2Fsecret.excalidrawlib")]
    [DataRow("https://libraries.excalidraw.com/libraries/author/%5Csecret.excalidrawlib")]
    [DataRow("https://127.0.0.1/libraries/secret.excalidrawlib")]
    [DataRow("http://example.com/library.excalidrawlib")]
    public void UnsafeCatalogDownloadsAreRejected(string source) => Assert.ThrowsExactly<ArgumentException>(() =>
        LibraryCatalogLink.GetDirectDownloadUri(new Uri(source)));
}
