using ExcalidrawZ.Canvas.Hosting;

namespace ExcalidrawZ.Canvas.Tests;

[TestClass]
public sealed class CanvasEndpointConfigurationTests
{
    private string directory = null!;
    private string ConfigPath => Path.Combine(directory, "Secrets.json");

    [TestInitialize]
    public void Initialize()
    {
        directory = Path.Combine(Path.GetTempPath(), $"ExcalidrawZ.Endpoints.Tests.{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
    }

    [TestCleanup]
    public void Cleanup() => Directory.Delete(directory, recursive: true);

    [TestMethod]
    public void MissingPrivateConfigurationDoesNotInventALocalCollaborationFallback()
    {
        CanvasEndpointConfiguration configuration = CanvasEndpointConfiguration.Load(ConfigPath);
        Assert.IsNull(configuration.CollaborationPage);
        Assert.ThrowsExactly<InvalidOperationException>(() => configuration.RequireCollaborationPage());
        Assert.IsFalse(File.Exists(ConfigPath));
    }

    [TestMethod]
    public void EmptyTemplateKeepsCollaborationUnconfigured()
    {
        File.WriteAllText(ConfigPath, """{"COLLAB_URL":""}""");
        Assert.IsNull(CanvasEndpointConfiguration.Load(ConfigPath).CollaborationPage);
    }

    [TestMethod]
    public void ReadsThePrivateEndpointWithoutAlteringTheConfiguration()
    {
        const string configuration = """{"COLLAB_URL":"  https://collaboration.example.test/editor/?native=1  "}""";
        File.WriteAllText(ConfigPath, configuration);
        Uri page = CanvasEndpointConfiguration.Load(ConfigPath).RequireCollaborationPage();
        Assert.AreEqual("https://collaboration.example.test/editor/?native=1", page.AbsoluteUri);
        Assert.AreEqual(configuration, File.ReadAllText(ConfigPath));
    }

    [TestMethod]
    [DataRow("http://collaboration.example.test/")]
    [DataRow("file:///C:/canvas/index.html")]
    [DataRow("https://user:password@collaboration.example.test/")]
    [DataRow("https://collaboration.example.test/#room=embedded,key")]
    public void RejectsInsecureOrAmbiguousCloudEndpoints(string endpoint)
    {
        File.WriteAllText(ConfigPath, System.Text.Json.JsonSerializer.Serialize(new { COLLAB_URL = endpoint }));
        Assert.ThrowsExactly<InvalidDataException>(() => CanvasEndpointConfiguration.Load(ConfigPath));
    }
}
