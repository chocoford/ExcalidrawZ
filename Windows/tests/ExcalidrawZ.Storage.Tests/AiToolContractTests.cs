using System.Text.Json.Nodes;
using ExcalidrawZ.Storage.AI;
using Microsoft.VisualStudio.TestTools.UnitTesting;
namespace ExcalidrawZ.Storage.Tests;
[TestClass]
public sealed class AiToolContractTests
{
    [TestMethod]
    public void CanonicalContractsKeepNestedSchemasAndNarrowPermissions()
    {
        string folder = Directory.CreateTempSubdirectory("ExcalidrawZ.Contracts.").FullName;
        try
        {
            var fixture = AiToolCatalog.Create(true, true);
            var edits = fixture.First(tool => tool!["name"]!.GetValue<string>() == "adjust_elements")!;
            edits["parameters"]!["oneOf"] = JsonNode.Parse("[{\"required\":[\"ops\"]},{\"required\":[\"approvalReason\"]}]");
            File.WriteAllText(Path.Combine(folder, AiToolContracts.AiFile), fixture.ToJsonString());
            var full = AiToolContracts.LoadAi(folder, true, true); Assert.HasCount(25, full);
            Assert.HasCount(2, full.First(tool => tool!["name"]!.GetValue<string>() == "adjust_elements")!["parameters"]!["oneOf"]!.AsArray());
            var narrowed = AiToolContracts.LoadAi(folder, false, false);
            Assert.IsFalse(narrowed.Any(tool => tool!["name"]!.GetValue<string>() is "adjust_elements" or "list_all_files"));
            Assert.IsTrue(narrowed.Any(tool => tool!["name"]!.GetValue<string>() == "web_search"));
            fixture.Add(fixture[0]!.DeepClone()); File.WriteAllText(Path.Combine(folder, AiToolContracts.AiFile), fixture.ToJsonString());
            Assert.ThrowsExactly<InvalidDataException>(() => AiToolContracts.LoadAi(folder, true, true));
        }
        finally { Directory.Delete(folder, true); }
    }
}
