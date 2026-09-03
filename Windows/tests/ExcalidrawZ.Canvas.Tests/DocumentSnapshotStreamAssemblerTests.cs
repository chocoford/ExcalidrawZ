using System.Security.Cryptography;
using System.Text;
using ExcalidrawZ.Canvas.Synchronization;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Canvas.Tests;

[TestClass]
public sealed class DocumentSnapshotStreamAssemblerTests
{
    [TestMethod]
    public void FinishReturnsVerifiedChunks()
    {
        byte[] bytes = Encoding.UTF8.GetBytes("{\"elements\":[],\"files\":{}}");
        string hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        DocumentSnapshotStreamAssembler assembler = new("stream-1");
        assembler.Start(bytes.Length);
        assembler.Append(0, Convert.ToBase64String(bytes[..10]));
        assembler.Append(1, Convert.ToBase64String(bytes[10..]));

        CollectionAssert.AreEqual(bytes, assembler.Finish(bytes.Length, hash));
    }

    [TestMethod]
    public void AppendRejectsOutOfOrderChunk()
    {
        DocumentSnapshotStreamAssembler assembler = new("stream-1");
        assembler.Start(2);

        Assert.Throws<InvalidDataException>(() => assembler.Append(1, "e30="));
    }
}
