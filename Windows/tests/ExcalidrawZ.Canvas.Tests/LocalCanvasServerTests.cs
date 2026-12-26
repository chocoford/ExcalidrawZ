using System.Net;
using ExcalidrawZ.Canvas.Hosting;

namespace ExcalidrawZ.Canvas.Tests;

[TestClass]
public sealed class LocalCanvasServerTests
{
    [TestMethod]
    public async Task OccupiedPreferredPortUsesOwnAssetsOnAnotherLoopbackPort()
    {
        string directory = Directory.CreateTempSubdirectory("ExcalidrawZ.PortCollision.").FullName;
        try
        {
            string first = Directory.CreateDirectory(Path.Combine(directory, "first")).FullName;
            string second = Directory.CreateDirectory(Path.Combine(directory, "second")).FullName;
            await File.WriteAllTextAsync(Path.Combine(first, "index.html"), "previous build");
            await File.WriteAllTextAsync(Path.Combine(second, "index.html"), "new build");
            await using LocalCanvasServer existing = new(first, 0); existing.Start();
            await using LocalCanvasServer next = new(second, existing.BaseUri!.Port); next.Start();
            Assert.AreNotEqual(existing.BaseUri.Port, next.BaseUri!.Port);
            Assert.AreEqual("127.0.0.1", next.BaseUri.Host);
            using HttpClient client = new();
            Assert.AreEqual("previous build", await client.GetStringAsync(existing.BaseUri));
            Assert.AreEqual("new build", await client.GetStringAsync(next.BaseUri));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [TestMethod]
    public async Task ServesIndexFromLoopback()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"ExcalidrawZ-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);

        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory, "index.html"), "<h1>canvas</h1>");
            await using LocalCanvasServer server = new(directory, 0);
            server.Start();

            using HttpClient client = new();
            string response = await client.GetStringAsync(server.BaseUri);

            Assert.AreEqual("<h1>canvas</h1>", response);
            CanvasDocumentNavigation room = new(new Uri(server.BaseUri!, "index.html"), "abcdefghijklmnopqrst,abcdefghijklmnopqrstuv");
            string roomResponse = await client.GetStringAsync(room.DocumentUri);
            Assert.AreEqual("<h1>canvas</h1>", roomResponse, "Fresh room navigation must serve the same local canvas bundle.");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public async Task RejectsPathTraversal()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"ExcalidrawZ-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);

        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory, "index.html"), "canvas");
            await using LocalCanvasServer server = new(directory, 0);
            server.Start();

            using HttpClient client = new();
            using HttpResponseMessage response = await client.GetAsync(
                new Uri(server.BaseUri!, "%2e%2e/secret.txt"));

            Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
