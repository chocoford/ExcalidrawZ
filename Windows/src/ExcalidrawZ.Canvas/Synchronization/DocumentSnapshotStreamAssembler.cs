using System.Security.Cryptography;
using System.Buffers;

namespace ExcalidrawZ.Canvas.Synchronization;

public sealed class DocumentSnapshotStreamAssembler(string streamId)
{
    private readonly ArrayBufferWriter<byte> content = new();
    private int nextChunkIndex;
    private long? expectedByteCount;
    private bool isFinished;

    public string StreamId { get; } =
        !string.IsNullOrWhiteSpace(streamId)
            ? streamId
            : throw new ArgumentException("A stream ID is required.", nameof(streamId));

    public void Start(long totalBytes)
    {
        ObjectDisposedException.ThrowIf(isFinished, this);
        if (totalBytes < 0)
        {
            throw new InvalidDataException("The snapshot byte count cannot be negative.");
        }
        expectedByteCount = totalBytes;
    }

    public void Append(int index, string base64)
    {
        ObjectDisposedException.ThrowIf(isFinished, this);
        if (index != nextChunkIndex)
        {
            throw new InvalidDataException(
                $"Unexpected snapshot chunk index. Expected {nextChunkIndex}, got {index}.");
        }

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(base64);
        }
        catch (FormatException exception)
        {
            throw new InvalidDataException($"Snapshot chunk {index} is not valid base64.", exception);
        }

        bytes.CopyTo(content.GetSpan(bytes.Length));
        content.Advance(bytes.Length);
        nextChunkIndex++;
    }

    public byte[] Finish(long totalBytes, string sha256)
    {
        ObjectDisposedException.ThrowIf(isFinished, this);
        isFinished = true;

        byte[] bytes = content.WrittenSpan.ToArray();
        long declaredBytes = expectedByteCount ?? totalBytes;
        if (totalBytes != declaredBytes || bytes.LongLength != declaredBytes)
        {
            throw new InvalidDataException(
                $"Snapshot byte count mismatch. Expected {declaredBytes}, received {bytes.LongLength}.");
        }

        string actualHash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        if (!string.Equals(actualHash, sha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Snapshot SHA-256 verification failed.");
        }

        return bytes;
    }
}
