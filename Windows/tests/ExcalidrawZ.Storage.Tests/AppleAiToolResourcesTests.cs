using System.Security.Cryptography;
using System.Text.Json.Nodes;
using ExcalidrawZ.Storage.AI;
using ExcalidrawZ.Storage.Mcp;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Storage.Tests;

[TestClass]
public sealed class AppleAiToolResourcesTests
{
    private const string AiPath = "ExcalidrawZ/SidebarTrailing/AIChat/Tools/";
    private const string McpPath = "ExcalidrawZ/Utils/MCP/Optimized/Resources/";

    [TestMethod]
    public void OriginalSchemaDefinitionsAndSeparateMcpDescriptionsSurviveLoading()
    {
        using Fixture fixture = new();
        fixture.Add(AiPath + "AdjustElementsTool/AdjustElementsToolSchema.json", """
          {"type":"object","properties":{"ops":{"items":{"$ref":"#/definitions/operation"}}},
           "definitions":{"operation":{"oneOf":[{"required":["id"]},{"required":["elements"]}]}},"required":["ops"]}
          """);
        fixture.Add(AiPath + "AdjustElementsTool/AdjustElementsToolDescription.md", "Complete original drawing instructions.\n");
        fixture.Add(McpPath + "ExcalidrawMCPOptimizedSchemas.json", """{"read_me":{"type":"object","properties":{}}}""");
        fixture.Add(McpPath + "ExcalidrawMCPOptimizedToolDescriptions.json", """{"read_me":"Original MCP-specific description."}""");
        fixture.Publish(); AppleAiToolResources resources = new(fixture.Directory);
        var schema = resources.LoadAiSchema("adjust_elements");
        Assert.AreEqual("#/definitions/operation", schema["properties"]!["ops"]!["items"]!["$ref"]!.GetValue<string>());
        Assert.HasCount(2, schema["definitions"]!["operation"]!["oneOf"]!.AsArray());
        Assert.AreEqual("Complete original drawing instructions.\n", resources.LoadDrawingDescription());
        Assert.AreEqual("Original MCP-specific description.", resources.LoadOptimizedCatalog()[0]!["description"]!.GetValue<string>());
        Assert.IsFalse(AiToolContracts.AiAvailable(fixture.Directory));
        Assert.IsFalse(AiToolContracts.McpAvailable(fixture.Directory));
    }

    [TestMethod]
    public void ModifiedOriginalCannotBeLoadedUnderItsOldHash()
    {
        using Fixture fixture = new(); string relative = AiPath + "AdjustElementsTool/AdjustElementsToolDescription.md";
        fixture.Add(relative, "original"); fixture.Publish();
        File.WriteAllText(Path.Combine(fixture.Directory, "Apple", relative), "modified");
        Assert.ThrowsExactly<InvalidDataException>(() => new AppleAiToolResources(fixture.Directory).LoadDrawingDescription());
    }

    [TestMethod]
    public void MismatchedMcpResourcesCannotAdvertiseAnIncompleteRegistry()
    {
        using Fixture fixture = new();
        fixture.Add(McpPath + "ExcalidrawMCPOptimizedSchemas.json", """{"read_me":{"type":"object"}}""");
        fixture.Add(McpPath + "ExcalidrawMCPOptimizedToolDescriptions.json", """{"other":"Different tool."}"""); fixture.Publish();
        Assert.ThrowsExactly<InvalidDataException>(() => new AppleAiToolResources(fixture.Directory).LoadOptimizedCatalog());
    }

    [TestMethod, TestCategory("OwnerResources")]
    public void ProvidedAppleResourcesLoadWithTheirOriginalSchemasAndDescriptions()
    {
        string? directory = Environment.GetEnvironmentVariable("EXCALIDRAWZ_APPLE_CONTRACTS_ROOT");
        if (string.IsNullOrEmpty(directory)) Assert.Inconclusive("Supply EXCALIDRAWZ_APPLE_CONTRACTS_ROOT to verify the owner-provided ignored bundle.");
        AppleAiToolResources resources = new(directory);
        foreach (string name in new[] { "read_file", "adjust_elements", "insert_math", "navigate_canvas" })
            Assert.AreEqual("object", resources.LoadAiSchema(name)["type"]!.GetValue<string>());
        StringAssert.Contains(resources.LoadAiSchema("adjust_elements").ToJsonString(), "approvalReason");
        Assert.HasCount(12, resources.LoadAiSchema("adjust_elements")["definitions"]!["operation"]!["oneOf"]!.AsArray());
        Assert.IsTrue(resources.LoadDrawingDescription().Length > 1000);
        var mcp = resources.LoadOptimizedCatalog(); Assert.HasCount(28, mcp);
        Assert.IsTrue(mcp.Any(tool => tool!["name"]!.GetValue<string>() == "read_me"));
        Assert.IsTrue(resources.LoadOptimizedInstructions().Length > 100);
        Assert.IsTrue(resources.LoadOptimizedReadMe().Length > 1000);
        var tools = mcp.Select(tool => tool!["name"]!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
        var contract = McpOptimizedContract.Load(directory, tools);
        Assert.HasCount(28, contract.Tools);
        Assert.AreEqual(resources.LoadOptimizedReadMe(), contract.ReadMe);
        tools.Add("missing_handler_schema");
        Assert.ThrowsExactly<InvalidDataException>(() => McpOptimizedContract.Load(directory, tools));
    }

    private sealed class Fixture : IDisposable
    {
        public string Directory { get; } = System.IO.Directory.CreateTempSubdirectory("ExcalidrawZ.AppleContracts.").FullName;
        private readonly JsonArray entries = [];
        public void Add(string relative, string text)
        {
            string path = Path.Combine(Directory, "Apple", relative); System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text);
            byte[] bytes = File.ReadAllBytes(path); entries.Add(new JsonObject { ["path"] = relative, ["size"] = bytes.Length, ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(bytes)) });
        }
        public void Publish() => File.WriteAllText(Path.Combine(Directory, "Apple", "source.json"),
            new JsonObject { ["schemaVersion"] = 1, ["gitBaseCommit"] = new string('a', 40), ["files"] = entries.DeepClone() }.ToJsonString());
        public void Dispose() => System.IO.Directory.Delete(Directory, true);
    }
}
