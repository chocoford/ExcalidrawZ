using System.Text.Json.Nodes;
using ExcalidrawZ.Storage.AI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Storage.Tests;

[TestClass]
public sealed class AiFileReaderTests
{
    [TestMethod]
    public void PaginationDefaultsCapsAndZeroMatchTheAppleReader()
    {
        JsonObject scene = JsonNode.Parse("""{"type":"excalidraw","version":2,"elements":[],"appState":{},"files":{}}""")!.AsObject();
        for (int index = 0; index < 150; index++) scene["elements"]!.AsArray().Add(JsonNode.Parse($$"""{"id":"e{{index}}","type":"rectangle","x":0,"y":0,"width":10,"height":10,"isDeleted":false}"""));
        var first = AiFileReader.Read(scene, new()); Assert.AreEqual(60, first["includedElements"]!.GetValue<int>()); Assert.AreEqual(90, first["truncatedElements"]!.GetValue<int>());
        var capped = AiFileReader.Read(scene, JsonNode.Parse("""{"limit":999}""")!.AsObject()); Assert.AreEqual(120, capped["includedElements"]!.GetValue<int>());
        var empty = AiFileReader.Read(scene, JsonNode.Parse("""{"offset":-2,"limit":0}""")!.AsObject()); Assert.AreEqual(0, empty["offset"]!.GetValue<int>()); Assert.HasCount(0, empty["elements"]!.AsArray());
        var tail = AiFileReader.Read(scene, JsonNode.Parse("""{"offset":140}""")!.AsObject()); Assert.AreEqual(10, tail["includedElements"]!.GetValue<int>()); Assert.IsFalse(tail.ContainsKey("truncatedElements"));
        Assert.AreEqual(2, AiFileReader.Read(scene, new() { ["limit"] = 2 })["includedElements"]!.GetValue<int>());
    }

    [TestMethod]
    public void QueriesSelectionsDeletedElementsAndResourceMetadataRemainNarrow()
    {
        var scene = JsonNode.Parse("""
          {"elements":[
           {"id":"caption","type":"text","text":"New label","originalText":"Old label","containerId":"shape","frameId":"frame","groupIds":["group"]},
           {"id":"picture","type":"image","fileId":"resource","status":"saved","isDeleted":true},
           {"id":"frame","type":"frame","name":"Architecture","link":"https://example.invalid"}],
           "appState":{"selectedElementIds":{"caption":true,"picture":false}},
           "files":{"resource":{"id":"resource","mimeType":"image/png","dataURL":"private image bytes","created":0}}}
          """)!.AsObject();
        var selected = AiFileReader.Read(scene, JsonNode.Parse("""{"query":" OLD LABEL ","types":["TEXT"],"selected_only":true,"frame_id":"frame","group_id":"group","include_files":true}""")!.AsObject());
        Assert.AreEqual(2, selected["totalElements"]!.GetValue<int>()); Assert.AreEqual(1, selected["matchingElements"]!.GetValue<int>());
        Assert.AreEqual("caption", selected["elements"]![0]!["id"]!.GetValue<string>());
        Assert.IsFalse(selected["files"]![0]!.AsObject().ContainsKey("dataURL")); Assert.AreEqual(-978307200d, selected["files"]![0]!["createdAt"]!.GetValue<double>());
        var deleted = AiFileReader.Read(scene, JsonNode.Parse("""{"query":"RESOURCE","include_deleted":true}""")!.AsObject());
        Assert.AreEqual(1, deleted["matchingElements"]!.GetValue<int>()); Assert.AreEqual("picture", deleted["elements"]![0]!["id"]!.GetValue<string>());
        Assert.AreEqual(1, AiFileReader.Read(scene, JsonNode.Parse("""{"query":"example.invalid"}""")!.AsObject())["matchingElements"]!.GetValue<int>());
        Assert.IsFalse(AiFileReader.Read(scene, new()).ContainsKey("files"));
    }

    [TestMethod]
    public void PointTruncationBindingsAndBoundsDoNotExposeRawDrawingData()
    {
        var scene = JsonNode.Parse("""
          {"elements":[{"id":"arrow","type":"arrow","x":4,"y":5,"width":10,"height":20,"seed":42,"strokeColor":"#ffffff",
           "points":[[0,0],[10,20]],"startBinding":{"elementId":"shape","focus":0,"gap":4,"fixedPoint":null},"endBinding":{"elementId":"other","fixedPoint":[1,0.5],"mode":"orbit"},
           "fixedSegments":[{"start":[0,0],"end":[1,2]}]}]}
          """)!.AsObject();
        var result = AiFileReader.Read(scene, JsonNode.Parse("""{"max_points":1}""")!.AsObject())["elements"]![0]!;
        Assert.IsFalse(result.AsObject().ContainsKey("seed")); Assert.AreEqual(4, result["bounds"]!["x"]!.GetValue<int>());
        Assert.AreEqual(2, result["pointCount"]!.GetValue<int>()); Assert.IsTrue(result["pointsTruncated"]!.GetValue<bool>());
        Assert.AreEqual("legacy", result["startBinding"]!["kind"]!.GetValue<string>()); Assert.AreEqual("fixed", result["endBinding"]!["kind"]!.GetValue<string>());
        Assert.AreEqual(2, result["fixedSegments"]![0]!["end"]!["y"]!.GetValue<int>());
        var unlimited = AiFileReader.Read(scene, JsonNode.Parse("""{"max_points":0}""")!.AsObject())["elements"]![0]!;
        Assert.HasCount(2, unlimited["points"]!.AsArray()); Assert.IsFalse(unlimited.AsObject().ContainsKey("pointsTruncated"));
        Assert.AreEqual(2, scene["elements"]![0]!["points"]!.AsArray().Count);
    }
}
