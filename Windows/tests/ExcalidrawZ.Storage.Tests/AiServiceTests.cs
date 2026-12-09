using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Storage.AI;
using ExcalidrawZ.Storage.Documents;
using ExcalidrawZ.Storage.Mcp;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Storage.Tests;

[TestClass]
public sealed class AiServiceTests
{
    [TestMethod]
    public async Task ActivityHistorySupportsMacAggregatePageSizeAndKeepsTheExistingDefault()
    {
        List<string> requests = [];
        using HttpClient http = new(new Handler(request =>
        {
            requests.Add(request.RequestUri!.Query);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"transactions\":[],\"totalCount\":0}") });
        }));
        AiServiceClient client = new(http, new Uri("https://ai.invalid/api/"), _ => Task.FromResult("test"));
        await client.ActivityAsync(); await client.ActivityAsync(2, 100);
        Assert.AreEqual("?page=1&pageSize=20", requests[0]); Assert.AreEqual("?page=2&pageSize=100", requests[1]);
        await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() => client.ActivityAsync(0));
        await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() => client.ActivityAsync(1, 101));
        Assert.AreEqual(2, requests.Count);
    }
    [TestMethod]
    public async Task WebSearchMatchesMacLlmKitRouteBodyAuthenticationAndCreditFailure()
    {
        using HttpClient http = new(new Handler(async request =>
        {
            Assert.AreEqual("https://ai.invalid/api/tools/web-search", request.RequestUri!.AbsoluteUri);
            Assert.AreEqual("Bearer test", request.Headers.Authorization!.ToString());
            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync())!;
            Assert.AreEqual("current information", body["arguments"]!.GetValue<string>());
            return new(HttpStatusCode.OK) { Content = new StringContent("{\"result\":\"Search results\",\"creditsUsed\":1}") };
        }));
        AiServiceClient client = new(http, new Uri("https://ai.invalid/api/"), _ => Task.FromResult("test"));
        Assert.AreEqual("Search results", await client.WebSearchAsync("current information"));
        using HttpClient limited = new(new Handler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.PaymentRequired))));
        var failure = await Assert.ThrowsExactlyAsync<AiServiceException>(() => new AiServiceClient(limited, new Uri("https://ai.invalid/api/"), _ => Task.FromResult("test")).WebSearchAsync("query"));
        Assert.AreEqual(HttpStatusCode.PaymentRequired, failure.Status);
        Assert.IsTrue(AiToolCatalog.Create(false, false).Any(tool => tool?["name"]?.GetValue<string>() == "web_search"));
    }
    [TestMethod]
    public async Task StreamUsesLlmKitWireFormatAndRunsToolsBeforeFinalAnswer()
    {
        int requestCount = 0, calls = 0; List<JsonObject> requests = [];
        using HttpClient http = new(new Handler(async request =>
        {
            Assert.AreEqual("https://ai.invalid/api/chat/stream", request.RequestUri!.AbsoluteUri);
            Assert.AreEqual("Bearer", request.Headers.Authorization!.Scheme);
            requests.Add(JsonNode.Parse(await request.Content!.ReadAsStringAsync())!.AsObject());
            string json = requestCount++ == 0 ? """{"id":"a","role":"assistant","toolCalls":[{"id":"t","name":"read_file","arguments":"{}"}]}"""
                : """{"id":"b","role":"assistant","toolCalls":[{"id":"u","name":"final_answer","arguments":"{\"answer\":\"Finished\"}"}]}""";
            return new(HttpStatusCode.OK) { Content = new StringContent("data: " + json + "\n\ndata: [DONE]\n\n", Encoding.UTF8, "text/event-stream") };
        }));
        AiServiceClient client = new(http, new Uri("https://ai.invalid/api/"), _ => Task.FromResult("test"));
        JsonArray messages = [new JsonObject { ["role"] = "user", ["content"] = "Read the current drawing" }];
        await new AiAgentSession(client).RunAsync("model", "excalidraw-canvas", messages, AiToolCatalog.Create(false, false),
            (_, _, _) => { calls++; return Task.FromResult(new JsonObject { ["files"] = new JsonArray(new JsonObject { ["type"] = "image", ["data"] = "data:image/png;base64,eA==" }) }); }, _ => Task.CompletedTask, CancellationToken.None);
        Assert.AreEqual(1, calls); Assert.AreEqual("excalidraw-canvas", requests[0]["agentID"]!.GetValue<string>());
        Assert.AreEqual("tool", requests[1]["messages"]![2]!["role"]!.GetValue<string>());
        Assert.IsFalse(requests[1]["messages"]![2]!["content"]!.GetValue<string>().Contains("base64", StringComparison.Ordinal));
        Assert.AreEqual("Finished", messages.Last()!["content"]!.GetValue<string>());
        Assert.AreEqual("tool", messages[^2]!["role"]!.GetValue<string>());
    }

    [TestMethod]
    public async Task NextAiTurnCompletesInterruptedToolBatchWithoutRepeatingTools()
    {
        using var stop = new CancellationTokenSource();
        JsonArray messages = [new JsonObject { ["role"] = "user", ["content"] = "Read the drawing" }];
        JsonArray tools = AiToolCatalog.Create(false, false);
        JsonArray? sentHistory = null;
        int requests = 0, executions = 0;
        AiAgentSession session = new(Stream);

        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => session.RunAsync("model", "agent", messages, tools,
            (_, _, _) =>
            {
                executions++;
                return Task.FromResult(new JsonObject { ["message"] = "Drawing read." });
            },
            message =>
            {
                if (message["toolCallId"]?.GetValue<string>() == "first") stop.Cancel();
                return Task.CompletedTask;
            }, stop.Token));

        messages.Add(new JsonObject { ["role"] = "user", ["content"] = "Continue" });
        await session.RunAsync("model", "agent", messages, tools,
            (_, _, _) => throw new InvalidOperationException("Previous tools must not be replayed."),
            _ => Task.CompletedTask, CancellationToken.None);

        Assert.AreEqual(1, executions);
        Assert.IsNotNull(sentHistory);
        Assert.AreEqual("first", sentHistory[2]!["toolCallId"]!.GetValue<string>());
        Assert.AreEqual("second", sentHistory[3]!["toolCallId"]!.GetValue<string>());
        Assert.AreEqual("No result was recorded for this tool call.", sentHistory[3]!["content"]!.GetValue<string>());
        Assert.AreEqual("Continue", sentHistory[4]!["content"]!.GetValue<string>());
        Assert.IsFalse(messages.Any(message => message?["toolCallId"]?.GetValue<string>() == "second"));

        async IAsyncEnumerable<JsonObject> Stream(JsonObject request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
        {
            await Task.Yield();
            token.ThrowIfCancellationRequested();
            if (requests++ == 0)
            {
                yield return JsonNode.Parse("""
                    {"role":"assistant","toolCalls":[{"id":"first","name":"read_file","arguments":"{}"},{"id":"second","name":"datetime","arguments":"{}"}]}
                    """)!.AsObject();
            }
            else
            {
                sentHistory = request["messages"]!.AsArray();
                yield return new JsonObject { ["role"] = "assistant", ["content"] = "Done." };
            }
        }
    }

    [TestMethod]
    public void MergeHandlesCumulativeAndDeltaChunksAndPermissionsNarrowToolCatalog()
    {
        var message = AiAgentSession.Merge(null, new JsonObject { ["content"] = "Hello" });
        AiAgentSession.Merge(message, new JsonObject { ["content"] = "Hello world" });
        AiAgentSession.Merge(message, new JsonObject { ["content"] = "!" });
        Assert.AreEqual("Hello world!", message["content"]!.GetValue<string>());
        var names = AiToolCatalog.Create(false, false).Select(item => item!["name"]!.GetValue<string>()).ToHashSet();
        Assert.IsTrue(names.Contains("read_file")); Assert.IsFalse(names.Contains("adjust_elements")); Assert.IsFalse(names.Contains("list_all_files"));
        Assert.AreEqual(512d, ArithmeticExpression.Evaluate("2 ^ 3 ^ 2")); Assert.AreEqual(-4d, ArithmeticExpression.Evaluate("-2^2"));
        Assert.ThrowsExactly<ArgumentException>(() => ArithmeticExpression.Evaluate("File.ReadAllText('secret')"));
        Assert.ThrowsExactly<ArgumentException>(() => ArithmeticExpression.Evaluate("1/0"));
        Assert.ThrowsExactly<ArgumentException>(() => ArithmeticExpression.Evaluate(new string('(', 100) + "1" + new string(')', 100)));
    }

    [TestMethod]
    public async Task AiCreditsErrorsPreserveHttpStatus()
    {
        using HttpClient http = new(new Handler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.PaymentRequired))));
        AiServiceClient client = new(http, new Uri("https://ai.invalid/"), _ => Task.FromResult("test"));
        var error = await Assert.ThrowsExactlyAsync<AiServiceException>(() => client.CreditsAsync()); Assert.AreEqual(HttpStatusCode.PaymentRequired, error.Status);
    }

    [TestMethod]
    public async Task ConversationUnlockKeepsSubsequentSavesEncryptedAndRelockRevokesAccess()
    {
        string directory = Directory.CreateTempSubdirectory("ExcalidrawZ.ChatLock.").FullName;
        try
        {
            using AiConversationStore store = new(directory, new AtomicFileDocumentStore());
            string id = Guid.NewGuid().ToString("N"), key = ExcalidrawZ.Domain.Documents.LockedContentEnvelope.GenerateRecoveryKey();
            var conversation = new AiConversation(id, "Private title", DateTimeOffset.UtcNow, "model", [new JsonObject { ["role"] = "user", ["content"] = "Private content" }], []);
            await store.SaveAsync(conversation); await store.LockAsync(id, key);
            await Assert.ThrowsExactlyAsync<LockedConversationException>(() => store.LoadAsync(id));
            Assert.AreEqual("Locked conversation", (await store.ListAsync()).Single().Title);
            var opened = await store.LoadAsync(id, key); Assert.AreEqual("Private title", opened!.Title);
            await store.SaveAsync(opened with { Title = "Still private" });
            Assert.IsTrue(ExcalidrawZ.Domain.Documents.LockedContentEnvelope.IsLocked(await File.ReadAllBytesAsync(Path.Combine(directory, id + ".json"))));
            store.RelockAll(); await Assert.ThrowsExactlyAsync<LockedConversationException>(() => store.LoadAsync(id));
        }
        finally { Directory.Delete(directory, true); }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task LockingWaitsForTitleRedactionAndCanBeRetried(bool relatedDrawing)
    {
        string directory = Directory.CreateTempSubdirectory("ExcalidrawZ.ChatLockRedaction.").FullName;
        try
        {
            string id = Guid.NewGuid().ToString("N"), key = LockedContentEnvelope.GenerateRecoveryKey();
            string drawing = Path.Combine(directory, "drawing.excalidraw");
            var conversation = new AiConversation(id, "Private title", DateTimeOffset.UtcNow, "model", [], [drawing]);
            using AiConversationStore store = new(directory, new AtomicFileDocumentStore());
            await store.SaveAsync(conversation);
            using AiConversationStore interrupted = new(directory, new FailingConversationIndexWriter());
            await Assert.ThrowsExactlyAsync<IOException>(() => LockAsync(interrupted));
            Assert.IsFalse(store.IsLocked(id));

            await LockAsync(store);
            Assert.IsTrue(store.IsLocked(id));
            Assert.AreEqual("Locked conversation", (await store.ListAsync()).Single().Title);
            Assert.AreEqual(conversation.Title, (await store.LoadAsync(id, key))!.Title);

            Task LockAsync(AiConversationStore target) =>
                relatedDrawing ? target.ProtectRelatedAsync(drawing, key) : target.LockAsync(id, key);
        }
        finally { Directory.Delete(directory, true); }
    }

    [TestMethod]
    public void WebFetchRejectsPrivateMappedAndTransitionAddresses()
    {
        foreach (string address in new[] { "127.0.0.1", "10.1.2.3", "172.20.1.1", "192.168.1.1", "169.254.169.254", "100.64.1.1", "::1", "fe80::1", "fc00::1", "::ffff:192.168.1.1", "2002:0a00:0001::1", "64:ff9b::a00:1" })
            Assert.IsFalse(PublicWebReader.IsPublicAddress(IPAddress.Parse(address)), address);
        Assert.IsTrue(PublicWebReader.IsPublicAddress(IPAddress.Parse("8.8.8.8")));
        Assert.IsTrue(PublicWebReader.IsPublicAddress(IPAddress.Parse("2606:4700:4700::1111")));
    }

    [TestMethod]
    public async Task OptimizedMcpCannotBeCalledWithoutEntitlement()
    {
        string directory = Directory.CreateTempSubdirectory("ExcalidrawZ.McpGate.").FullName;
        try
        {
            bool called = false;
            McpBasicRuntime runtime = new(directory, new AtomicFileDocumentStore(), (_, _, _) => throw new InvalidOperationException());
            runtime.OptimizedEnabled = () => false;
            runtime.OptimizedTools = [new JsonObject { ["name"] = "adjust_elements" }];
            runtime.CallOptimized = (_, _, _) => { called = true; return Task.FromResult(new JsonObject()); };
            var reply = await runtime.HandleAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = "adjust_elements", ["arguments"] = new JsonObject() } });
            Assert.IsFalse(called); Assert.IsNotNull(reply!["error"]);
        }
        finally { Directory.Delete(directory, true); }
    }
    private sealed class FailingConversationIndexWriter : IAtomicDocumentStore
    {
        private readonly AtomicFileDocumentStore inner = new();
        public Task WriteAsync(string destinationPath, ReadOnlyMemory<byte> content, CancellationToken cancellationToken = default) =>
            Path.GetFileName(destinationPath) == "index.json"
                ? throw new IOException("Could not update the conversation index.")
                : inner.WriteAsync(destinationPath, content, cancellationToken);
    }

    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request); }
}
