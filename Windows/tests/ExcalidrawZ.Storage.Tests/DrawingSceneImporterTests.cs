using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using ExcalidrawZ.Storage.Documents;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Storage.Tests;

[TestClass]
public sealed class DrawingSceneImporterTests
{
    private const string Scene = "{\"type\":\"excalidraw\",\"elements\":[{\"type\":\"text\",\"text\":\"你好 ∑\"}],\"appState\":{},\"files\":{}}";

    [TestMethod]
    public void ReadsCompressedSvgWithUnicodeScene()
    {
        string payload = CompressedPayload();
        string svg = "<svg><!-- payload-type:application/vnd.excalidraw+json --><!-- payload-version:2 --><!-- payload-start -->\n" +
            Convert.ToBase64String(Encoding.UTF8.GetBytes(payload)) + "\n<!-- payload-end --></svg>";
        AssertScene(DrawingSceneImporter.Read(Encoding.UTF8.GetBytes(svg), ".svg").ToJson());
    }

    [TestMethod]
    public void FindsSceneAfterOtherPngTextAndPreservesUnicode()
    {
        byte[] png = Png(Chunk("tEXt", Encoding.Latin1.GetBytes("Author\0Example")),
            Chunk("tEXt", Encoding.Latin1.GetBytes("application/vnd.excalidraw+json\0" + CompressedPayload())));
        AssertScene(DrawingSceneImporter.Read(png, ".PNG").ToJson());
    }

    [TestMethod]
    public void RejectsTruncatedPngAndCorruptSceneChecksum()
    {
        byte[] png = Png(Chunk("tEXt", Encoding.Latin1.GetBytes("application/vnd.excalidraw+json\0" + CompressedPayload())));
        Assert.ThrowsExactly<InvalidDataException>(() => DrawingSceneImporter.Read(png.AsSpan(0, 19), ".png"));
        Assert.ThrowsExactly<InvalidDataException>(() => DrawingSceneImporter.Read(png.AsSpan(0, png.Length - 12), ".png"));
        byte[] invalidEnd = (byte[])png.Clone();
        invalidEnd[^1] ^= 1;
        Assert.ThrowsExactly<InvalidDataException>(() => DrawingSceneImporter.Read(invalidEnd, ".png"));
        png[50] ^= 1;
        Assert.ThrowsExactly<InvalidDataException>(() => DrawingSceneImporter.Read(png, ".png"));
    }

    [TestMethod]
    public async Task ImageImportCreatesEditableDrawingWithoutChangingSource()
    {
        using TemporaryDirectory source = new();
        using TemporaryDirectory library = new();
        string payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(CompressedPayload()));
        string svg = "<svg><!-- payload-type:application/vnd.excalidraw+json --><!-- payload-start -->" + payload + "<!-- payload-end --></svg>";
        string path = Path.Combine(source.Path, "Diagram.excalidraw.svg");
        await File.WriteAllTextAsync(path, svg);
        var result = await new LibraryWorkspaceService(library.Path).ImportAsync([path], library.Path);
        Assert.AreEqual("Diagram.excalidraw", Path.GetFileName(result[0]));
        AssertScene(await File.ReadAllTextAsync(result[0]));
        Assert.AreEqual(svg, await File.ReadAllTextAsync(path));
    }

    private static void AssertScene(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        Assert.AreEqual("你好 ∑", document.RootElement.GetProperty("elements")[0].GetProperty("text").GetString());
    }

    [TestMethod]
    public void PlainImagesCanFallBackButDamagedEmbeddedScenesCannot()
    {
        Assert.IsNull(DrawingSceneImporter.ReadEmbeddedImage(Png(), ".png"));
        Assert.IsNull(DrawingSceneImporter.ReadEmbeddedImage(Encoding.UTF8.GetBytes("<svg viewBox='0 0 80 40'/>"), ".svg"));
        byte[] png = Png(Chunk("tEXt", Encoding.Latin1.GetBytes("application/vnd.excalidraw+json\0" + CompressedPayload())));
        AssertScene(DrawingSceneImporter.ReadEmbeddedImage(png, ".png")!.ToJson());
        png[50] ^= 1;
        Assert.ThrowsExactly<InvalidDataException>(() => DrawingSceneImporter.ReadEmbeddedImage(png, ".png"));
        Assert.ThrowsExactly<InvalidDataException>(() => DrawingSceneImporter.ReadEmbeddedImage([1, 2, 3], ".png"));
    }

    private static string CompressedPayload()
    {
        using MemoryStream bytes = new();
        using (ZLibStream compressor = new(bytes, CompressionLevel.Optimal, leaveOpen: true)) compressor.Write(Encoding.UTF8.GetBytes(Scene));
        return JsonSerializer.Serialize(new { encoded = Encoding.Latin1.GetString(bytes.ToArray()), encoding = "bstring", compressed = true, version = "1" });
    }

    private static byte[] Png(params byte[][] chunks)
    {
        using MemoryStream bytes = new();
        bytes.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        foreach (byte[] chunk in chunks) bytes.Write(chunk);
        bytes.Write(Chunk("IEND", []));
        return bytes.ToArray();
    }

    private static byte[] Chunk(string type, byte[] data)
    {
        byte[] bytes = new byte[data.Length + 12];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, (uint)data.Length);
        Encoding.ASCII.GetBytes(type).CopyTo(bytes, 4);
        data.CopyTo(bytes, 8);
        uint crc = uint.MaxValue;
        foreach (byte value in bytes.AsSpan(4, 4 + data.Length))
        {
            crc ^= value;
            for (int i = 0; i < 8; i++) crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xedb88320u : 0);
        }
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(data.Length + 8), ~crc);
        return bytes;
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("ExcalidrawZ.SceneImport.Tests.").FullName;
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
