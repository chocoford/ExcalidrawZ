using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using ExcalidrawZ.Storage.Documents;
using ExcalidrawZ.Storage.Mcp;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Storage.Tests;

[TestClass]
public sealed class McpRuntimeTests
{
    [TestMethod]
    public async Task BasicViewRestoresCheckpointAndAppliesDeletePseudoElement()
    {
        using TestDirectory directory = new(); JsonArray? published = null;
        McpBasicRuntime runtime = new(directory.Path, new AtomicFileDocumentStore(), (elements, _, _) =>
        {
            published = elements.DeepClone().AsArray(); return Task.FromResult(new McpPublishedDiagram("diagram", new JsonObject { ["elements"] = elements.DeepClone() }));
        });
        var first = await runtime.HandleAsync(Call("create_view", new() { ["elements"] = "[{\"id\":\"a\",\"type\":\"rectangle\"}]" }));
        Assert.IsNull(first!["error"]);
        var second = await runtime.HandleAsync(Call("create_view", new() { ["elements"] = "[{\"type\":\"restoreCheckpoint\",\"id\":\"diagram\"},{\"type\":\"delete\",\"ids\":\"a\"},{\"id\":\"b\",\"type\":\"ellipse\"}]" }));
        Assert.IsNull(second!["error"]); Assert.HasCount(1, published!); Assert.AreEqual("b", published![0]!["id"]!.GetValue<string>());
    }

    [TestMethod]
    public async Task ServerSupportsChunkedJsonAndRejectsForeignOrigin()
    {
        await using LoopbackMcpServer server = new((request, _) => Task.FromResult<JsonNode?>(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = request["id"]?.DeepClone(), ["result"] = new JsonObject() }));
        server.Start(0); using HttpClient client = new();
        Uri endpoint = new($"http://127.0.0.1:{server.Port}/mcp");
        using var response = await client.PostAsJsonAsync(endpoint, new { jsonrpc = "2.0", id = 1, method = "ping" });
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        using var attack = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = JsonContent.Create(new { jsonrpc = "2.0", id = 2, method = "ping" }) };
        attack.Headers.Add("Origin", "https://untrusted.invalid");
        using var denied = await client.SendAsync(attack); Assert.AreEqual(HttpStatusCode.Forbidden, denied.StatusCode);
    }

    [TestMethod]
    public async Task ResolvedViewHasAnAggregateCheckpointBudget()
    {
        JsonArray checkpoint = new(new JsonObject { ["type"] = "text", ["text"] = new string('a', 2_000_000) });
        const string restore = "{\"type\":\"restoreCheckpoint\",\"id\":\"drawing\"}";
        Task<JsonNode?> Read(string _, CancellationToken __) => Task.FromResult<JsonNode?>(checkpoint);

        var (elements, _, _) = await McpViewInput.ResolveAsync($"[{restore},{restore}]", Read, CancellationToken.None);
        Assert.HasCount(2, elements);
        await Assert.ThrowsExactlyAsync<ArgumentException>(
            () => McpViewInput.ResolveAsync($"[{restore},{restore},{restore}]", Read, CancellationToken.None));
    }

    [TestMethod]
    public async Task CheckpointIdsAreOpaqueAndCannotEscapeTheirDirectory()
    {
        using TestDirectory directory = new();
        McpBasicRuntime runtime = new(directory.Path, new AtomicFileDocumentStore(), (_, _, _) => throw new InvalidOperationException());
        await runtime.HandleAsync(Call("save_checkpoint", new() { ["id"] = "../../outside", ["data"] = "{\"elements\":[]}" }));
        Assert.HasCount(1, Directory.GetFiles(directory.Path));
        var result = await runtime.HandleAsync(Call("read_checkpoint", new() { ["id"] = "../../outside" }));
        Assert.IsFalse(result!["result"]!["isError"]!.GetValue<bool>());
    }

    [TestMethod]
    public async Task OptimizedRuntimeReturnsAttachmentsAndKeepsBasicModeSeparate()
    {
        using TestDirectory directory = new();
        bool optimized = true;
        McpBasicRuntime runtime = new(directory.Path, new AtomicFileDocumentStore(), (_, _, _) => throw new InvalidOperationException())
        {
            OptimizedEnabled = () => optimized,
            OptimizedReadMe = "Original optimized guide",
            OptimizedTools = new JsonArray(new JsonObject { ["name"] = "read_me" }, new JsonObject { ["name"] = "export" }),
            CallOptimized = (_, _, _) => Task.FromResult(new JsonObject
            {
                ["message"] = "Exported.", ["fileName"] = "drawing.pdf", ["mimeType"] = "application/pdf",
                ["sizeBytes"] = 5, ["uri"] = "resource://excalidrawz/canvas/drawing.pdf", ["artifactData"] = "JVBERi0=",
            }),
        };
        var guide = await runtime.HandleAsync(Call("read_me", new()));
        Assert.AreEqual("Original optimized guide", guide!["result"]!["content"]![0]!["text"]!.GetValue<string>());
        var export = (await runtime.HandleAsync(Call("export", new())))!["result"]!;
        Assert.AreEqual("JVBERi0=", export["content"]![1]!["resource"]!["blob"]!.GetValue<string>());
        Assert.IsNull(export["structuredContent"]!["artifactData"]);
        optimized = false;
        var denied = await runtime.HandleAsync(Call("export", new()));
        Assert.AreEqual(-32602, denied!["error"]!["code"]!.GetValue<int>());
    }
    private static JsonObject Call(string name, JsonObject arguments) => new() { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = name, ["arguments"] = arguments } };
    private sealed class TestDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("ExcalidrawZ.MCP.Tests.").FullName;
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
