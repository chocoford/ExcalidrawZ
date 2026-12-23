using System.Security.Cryptography;
using System.Text;
using ExcalidrawZ.Domain.Documents;

namespace ExcalidrawZ.Storage.Documents;

/// <summary>Keeps the last room scene for offline covers, independently of its editable local drawing.</summary>
public sealed class CollaborationPreviewStore(string directory, IAtomicDocumentStore? documentWriter = null)
{
    private readonly IAtomicDocumentStore writer = documentWriter ?? new AtomicFileDocumentStore();

    public string GetPath(string roomId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(roomId);
        string key = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(roomId)));
        return Path.Combine(directory, key + ".excalidraw");
    }

    public async Task<string> SaveAsync(string roomId, ExcalidrawDocument snapshot, CancellationToken cancellationToken = default)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(snapshot.ToJson(writeIndented: false));
        await writer.WriteAsync(GetPath(roomId), bytes, cancellationToken).ConfigureAwait(false);
        return DocumentFileAccess.ComputeVersion(bytes);
    }
}
