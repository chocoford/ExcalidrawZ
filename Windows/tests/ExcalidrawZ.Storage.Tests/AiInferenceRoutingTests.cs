using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using ExcalidrawZ.Domain.Preferences;
using ExcalidrawZ.Storage.AI;
using ExcalidrawZ.Storage.Mcp;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Storage.Tests;

[TestClass]
public sealed class AiInferenceRoutingTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task SchemePreflightsBothResourcesAndKeepsBillingRoutesSeparate(bool byok)
    {
        string[] expected = ["/schemes/excalidraw-canvas", "/access/evaluate", "/access/evaluate",
            byok ? "/schemes/byok/stream" : "/schemes/stream"];
        int requestIndex = 0;
        using HttpClient http = new(new Handler(async request =>
        {
            int index = requestIndex++;
            Assert.AreEqual(expected[index], request.RequestUri!.AbsolutePath);
            Assert.AreEqual("test-app-token", request.Headers.Authorization?.Parameter);
            Assert.AreEqual(byok && index == 3, request.Headers.Contains("X-LLM-BYOK-Key"));
            if (index == 0) return Scheme();
            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync())!.AsObject();
            if (index < 3)
            {
                Assert.AreEqual(byok ? "byok" : "platform", body["billingSource"]!.GetValue<string>());
                Assert.AreEqual("invoke", body["action"]!.GetValue<string>());
                Assert.AreEqual(index == 1 ? "inference" : "agent", body["kind"]!.GetValue<string>());
                Assert.AreEqual(index == 2 && !byok ? "default" : null, body["modelProfileID"]?.GetValue<string>());
                return Respond("""{"allowed":true}""");
            }
            Assert.AreEqual("excalidraw-canvas", body["scheme"]!["schemeID"]!.GetValue<string>());
            Assert.AreEqual(byok ? null : "default", body["scheme"]!["profileID"]?.GetValue<string>());
            Assert.AreEqual(byok ? "openai/gpt-4o-latest" : null, body["byokModelID"]?.GetValue<string>());
            Assert.IsFalse(body.ContainsKey("model"));
            Assert.IsTrue(body["parameters"] is JsonObject { Count: 0 });
            if (byok)
            {
                var configuration = JsonNode.Parse(Convert.FromBase64String(request.Headers.GetValues("X-LLM-BYOK-Configuration").Single()));
                Assert.AreEqual("chat_completions", configuration!["apiFormat"]!.GetValue<string>());
                Assert.AreEqual("chatgpt-4o-latest", configuration["modelMapping"]!["aliases"]!["openai/gpt-4o-latest"]!.GetValue<string>());
                Assert.IsTrue(request.Headers.CacheControl?.NoStore == true);
                Assert.IsFalse(body.ToJsonString().Contains("test-provider-key", StringComparison.Ordinal));
            }
            return Respond("event: message\r\ndata: {\"role\":\"assistant\",\r\ndata: \"id\":\"1\",\"content\":\"Hi\"}\r\n\r\ndata: [DONE]\r\n\r\n", "text/event-stream");
        }));
        var client = Managed(http);
        JsonObject turn = new() { ["model"] = "must-not-override", ["messages"] = new JsonArray() };
        var stream = byok
            ? client.StreamByokSchemeAsync("excalidraw-canvas", "openai/gpt-4o-latest", OpenAi(), "test-provider-key", turn)
            : client.StreamSchemeAsync("excalidraw-canvas", null, turn);
        var output = await ReadAsync(stream);
        Assert.AreEqual(expected.Length, requestIndex);
        Assert.AreEqual("Hi", output.Single()["content"]!.GetValue<string>());
    }

    [TestMethod]
    public async Task SchemeDenialNeverSendsMessagesAndTruncatedStreamNeverExecutesTools()
    {
        int evaluations = 0;
        using HttpClient denied = new(new Handler(request => Task.FromResult(request.RequestUri!.AbsolutePath switch
        {
            "/schemes/excalidraw-canvas" => Scheme(),
            "/access/evaluate" => Respond(++evaluations == 1 ? """{"allowed":true}""" : """{"allowed":false}"""),
            _ => throw new InvalidOperationException("Inference ran after a denial."),
        })));
        var failure = await Assert.ThrowsExactlyAsync<AiServiceException>(() => ReadAsync(Managed(denied).StreamSchemeAsync("excalidraw-canvas", "default", new())));
        Assert.AreEqual(HttpStatusCode.Forbidden, failure.Status);

        using HttpClient truncated = new(new Handler(request => Task.FromResult(request.RequestUri!.AbsolutePath switch
        {
            "/schemes/excalidraw-canvas" => Scheme(),
            "/access/evaluate" => Respond("""{"allowed":true}"""),
            _ => Respond("data: {\"role\":\"assistant\",\"id\":\"a\",\"toolCalls\":[{\"id\":\"1\",\"name\":\"adjust_elements\",\"arguments\":\"{}\"}]}\n\ndata: [DONE]\n", "text/event-stream"),
        })));
        AiAgentSession agent = new((turn, token) => Managed(truncated).StreamSchemeAsync("excalidraw-canvas", "default", turn, token));
        await Assert.ThrowsExactlyAsync<IOException>(() => agent.RunAsync("default", "excalidraw-canvas", [], AiToolCatalog.Create(true, true),
            (_, _, _) => throw new InvalidOperationException("A partial tool call executed."), _ => Task.CompletedTask, CancellationToken.None));
    }

    [TestMethod]
    public async Task BasicByokCallsTheProviderAndRequiresCompleteToolCalls()
    {
        using HttpClient http = new(new Handler(async request =>
        {
            Assert.AreEqual("https://api.openai.com/v1/chat/completions", request.RequestUri!.AbsoluteUri);
            Assert.AreEqual("Bearer test-provider-key", request.Headers.Authorization!.ToString());
            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync())!;
            Assert.AreEqual("chatgpt-4o-latest", body["model"]!.GetValue<string>());
            Assert.IsFalse(body["store"]!.GetValue<bool>());
            Assert.AreEqual("image_url", body["messages"]![0]!["content"]![1]!["type"]!.GetValue<string>());
            return Respond("""
                data: {"choices":[{"delta":{"tool_calls":[{"index":0,"id":"tool-1","function":{"name":"adjust_elements","arguments":"{"}}]},"finish_reason":null}]}

                data: {"choices":[{"delta":{"tool_calls":[{"index":0,"function":{"arguments":"}"}}]},"finish_reason":"tool_calls"}]}

                data: [DONE]


                """, "text/event-stream");
        }));
        JsonArray messages = [new JsonObject { ["role"] = "user", ["content"] = "Draw", ["files"] = new JsonArray(new JsonObject
            { ["type"] = "base64EncodedImage", ["data"] = "data:image/png;base64,eA==" }) }];
        var output = await ReadAsync(new AiByokClient(http, OpenAi()).StreamAsync("test-provider-key", "openai/gpt-4o-latest", messages, AiToolCatalog.Create(true, false)));
        Assert.AreEqual("{}", output.Last()["toolCalls"]![0]!["arguments"]!.GetValue<string>());
        Assert.AreEqual("tool-1", output.Last()["toolCalls"]![0]!["id"]!.GetValue<string>());
    }

    [TestMethod]
    public async Task ReplaceViewAuthorizesEveryRetryAndWritesOncePerDrawing()
    {
        await using McpReplaceViewReplay replay = new();
        int writes = 0;
        Task Allow(CancellationToken _) => Task.CompletedTask;
        async Task<JsonObject> Apply(CancellationToken token)
        {
            await Task.Yield(); token.ThrowIfCancellationRequested(); writes++;
            return new() { ["appFileHistoryCheckpointStatus"] = "recorded", ["appPostCheckpointId"] = "private-id" };
        }
        var first = replay.RunAsync("A", " update ", Allow, Apply);
        var retry = replay.RunAsync("A", "update", Allow, Apply);
        var results = await Task.WhenAll(first, retry);
        Assert.AreEqual(1, writes);
        Assert.AreEqual(" update ", results[0]["clientUpdateId"]!.GetValue<string>());
        Assert.AreEqual("update", results[1]["clientUpdateId"]!.GetValue<string>());
        Assert.IsFalse(results[0].ContainsKey("appPostCheckpointId"));
        await replay.RunAsync("B", "update", Allow, Apply);
        Assert.AreEqual(2, writes);
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => replay.RunAsync("A", "update", _ => throw new UnauthorizedAccessException(), Apply));
        Assert.AreEqual(2, writes);
    }

    [TestMethod]
    [DataRow("openrouter", "openrouter:web_search")]
    [DataRow("openai", "web_search_options")]
    [DataRow("dashscope", "enable_search")]
    [DataRow("groq", "browser_search")]
    public async Task HostedSearchUsesPinnedWireFormatOnlyForDirectInference(string provider, string feature)
    {
        var preset = AiByokPreset.All.Single(item => item.Id == provider);
        var configuration = new AiByokConfiguration(new("test", preset.Name, provider, preset.BaseUrl, "test-model", WebSearchEnabled: true));
        int requests = 0;
        using HttpClient http = new(new Handler(async request =>
        {
            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync())!.AsObject();
            bool normal = requests++ == 0;
            bool hasSearch = body.ContainsKey(feature) ||
                body["tools"]?.AsArray().Any(tool => tool?["type"]?.GetValue<string>() == feature) == true;
            Assert.AreEqual(normal, hasSearch);
            if (!normal) return Respond("""{"choices":[{"finish_reason":"stop","message":{"content":"- summary"}}]}""");
            Assert.IsTrue(body["tools"]!.AsArray().Any(tool => tool?["type"]?.GetValue<string>() == "function"));
            return Respond("data: {\"choices\":[{\"delta\":{\"content\":\"Answer\"},\"finish_reason\":\"stop\"}]}\n\ndata: [DONE]\n\n", "text/event-stream");
        }));
        AiByokClient client = new(http, configuration);
        await ReadAsync(client.StreamAsync("test-key", "test-model", [], AiToolCatalog.Create(false, false)));
        await client.ChatAsync("test-key", "test-model", []);
        Assert.AreEqual(2, requests);
    }

    [TestMethod]
    public void ImageCapabilityFollowsKnownModelAndPresetAliases()
    {
        Assert.IsTrue(AiModelCapabilities.SupportsImages("openai/gpt-4o"));
        Assert.IsTrue(AiModelCapabilities.SupportsImages("gpt-4o", OpenAi()));
        Assert.IsFalse(AiModelCapabilities.SupportsImages("gpt-4o"));
        Assert.IsFalse(AiModelCapabilities.SupportsImages("openai/gpt-3.5-turbo", OpenAi()));
        Assert.IsFalse(AiModelCapabilities.SupportsImages("unknown", OpenAi()));
        Assert.AreEqual(128_000, AiModelCapabilities.ContextWindow("gpt-4o", OpenAi()));
    }

    [TestMethod]
    public async Task OptimizedByokModelDiscoveryUsesTheBoundConnectionWithoutInference()
    {
        int requests = 0;
        using HttpClient http = new(new Handler(async request =>
        {
            requests++;
            Assert.AreEqual(HttpMethod.Post, request.Method);
            Assert.AreEqual("/chat/byok/models", request.RequestUri!.AbsolutePath);
            Assert.AreEqual("test-app-token", request.Headers.Authorization?.Parameter);
            Assert.AreEqual("test-provider-key", request.Headers.GetValues("X-LLM-BYOK-Key").Single());
            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync())!.AsObject();
            Assert.AreEqual(0, body.Count);
            return Respond("""{"data":[{"id":"gpt-4o-mini"},{"id":"gpt-4o"},{"id":"gpt-4o-mini"}]}""");
        }));
        var models = await Managed(http).ListByokModelsAsync(OpenAi(), "test-provider-key");
        string[] expected = ["gpt-4o-mini", "gpt-4o"];
        CollectionAssert.AreEquivalent(expected, models.ToArray());
        Assert.AreEqual(1, requests);
    }

    [TestMethod]
    public void PreventiveCompactionUsesActiveContextAndEightyPercent()
    {
        var archived = new JsonObject { ["role"] = "user", ["content"] = new string('稿', 1000), ["isCompactedOut"] = true };
        JsonArray context = [archived, new JsonObject { ["role"] = "user", ["content"] = new string('图', 80) }];
        Assert.IsTrue(AiConversationContext.ShouldCompact(context, 100));
        Assert.IsFalse(AiConversationContext.ShouldCompact(context, 101));
        Assert.IsFalse(AiConversationContext.ShouldCompact(context, null));
    }

    [TestMethod]
    public async Task OverflowCompactsAndRetriesWithoutRepeatingACompletedTool()
    {
        JsonArray messages = [new JsonObject { ["role"] = "user", ["content"] = "Draw a shape" }];
        int starts = 0, calls = 0, summaries = 0;
        async IAsyncEnumerable<JsonObject> Stream(JsonObject request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
        {
            await Task.Yield();
            token.ThrowIfCancellationRequested();
            var context = request["messages"]!.AsArray();
            if (++starts == 2)
            {
                Assert.IsTrue(context.Last() is JsonObject previous && !previous.ContainsKey("proposal"));
                throw new AiContextOverflowException();
            }
            if (starts == 3)
            {
                Assert.AreEqual(1, context.Count);
                Assert.IsTrue(context[0]!["isCompactSummary"]!.GetValue<bool>());
                yield return new() { ["role"] = "assistant", ["content"] = "Finished" };
                yield break;
            }
            yield return new()
            {
                ["role"] = "assistant", ["toolCalls"] = new JsonArray(new JsonObject
                {
                    ["id"] = "operation", ["name"] = "adjust_elements", ["arguments"] = "{}",
                }),
            };
        }
        AiAgentSession agent = new(Stream, compact: token => AiConversationContext.CompactAsync(messages, (prompt, _) =>
        {
            summaries++;
            Assert.IsTrue(prompt[1]!["content"]!.GetValue<string>().Contains("tool_call adjust_elements", StringComparison.Ordinal));
            return Task.FromResult(new JsonObject { ["content"] = "- One shape drawn." });
        }, token));
        await agent.RunAsync("model", "excalidraw-canvas", messages, AiToolCatalog.Create(true, false), (_, _, _) =>
        {
            calls++;
            return Task.FromResult(new JsonObject { ["message"] = "Drawn", ["proposal"] = new JsonObject { ["kind"] = "excalidrawz.aiProposal.v1" } });
        }, _ => Task.CompletedTask, CancellationToken.None);
        Assert.AreEqual(3, starts);
        Assert.AreEqual(1, calls);
        Assert.AreEqual(1, summaries);
        Assert.IsFalse(AiConversationContext.IsActive(messages[0]!.AsObject()));
        Assert.IsNotNull(messages[2]!["proposal"]);
        Assert.AreEqual("Finished", messages.Last()!["content"]!.GetValue<string>());
    }

    [TestMethod]
    public async Task FailedSummaryPreservesHistory()
    {
        JsonArray messages = [new JsonObject { ["role"] = "user", ["content"] = "Original" }];
        string original = messages.ToJsonString();
        await Assert.ThrowsExactlyAsync<IOException>(() => AiConversationContext.CompactAsync(messages,
            (_, _) => Task.FromResult(new JsonObject { ["content"] = "" }), CancellationToken.None));
        Assert.AreEqual(original, messages.ToJsonString());
    }

    private static AiByokConfiguration OpenAi() => new(new AiByokProfile("test", "OpenAI", "openai", "https://api.openai.com/v1/", "gpt-4o-latest"));
    private static AiServiceClient Managed(HttpClient client) => new(client, new Uri("https://ai.invalid/"), _ => Task.FromResult("test-app-token"));
    private static HttpResponseMessage Scheme() => Respond("""
        {"id":"excalidraw-canvas","kind":"conversation","defaultProfileID":"default","profiles":[{"id":"default","name":"Default","rank":1,"isVisible":true}]}
        """);
    private static HttpResponseMessage Respond(string body, string type = "application/json") => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, type) };
    private static async Task<List<JsonObject>> ReadAsync(IAsyncEnumerable<JsonObject> stream)
    {
        List<JsonObject> result = [];
        await foreach (var chunk in stream) result.Add(chunk);
        return result;
    }

    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request);
    }
}
