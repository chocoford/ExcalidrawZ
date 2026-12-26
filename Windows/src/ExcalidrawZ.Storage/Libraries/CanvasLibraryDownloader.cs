using System.Text;
using ExcalidrawZ.Domain.Libraries;

namespace ExcalidrawZ.Storage.Libraries;

public sealed record LibraryDownloadProgress(long BytesReceived, long? TotalBytes, bool IsDownloaded = false)
{
    public double? Percentage => TotalBytes is > 0 ? Math.Clamp(BytesReceived * 100d / TotalBytes.Value, 0, 100) : null;
}

public sealed class CanvasLibraryDownloader(HttpClient client)
{
    public async Task<CanvasLibrary> DownloadAsync(
        Uri uri, IProgress<LibraryDownloadProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        Uri downloadUri = LibraryCatalogLink.GetDirectDownloadUri(uri);
        progress?.Report(new(0, null));
        using HttpRequestMessage request = new(HttpMethod.Get, downloadUri);
        request.Headers.UserAgent.ParseAdd("ExcalidrawZ");
        request.Headers.Accept.ParseAdd("application/json");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"Could not download the library from {downloadUri.Host} (HTTP {(int)response.StatusCode} {response.ReasonPhrase}). Retry or import a local library file.", null, response.StatusCode);
        long? total = response.Content.Headers.ContentLength;
        if (total > ExcalidrawLibraryDocument.MaxFileBytes) throw new InvalidDataException("Choose a library smaller than 32 MB.");
        progress?.Report(new(0, total));
        await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using MemoryStream data = new();
        byte[] buffer = new byte[64 * 1024];
        int length;
        while ((length = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (data.Length + length > ExcalidrawLibraryDocument.MaxFileBytes) throw new InvalidDataException("Choose a library smaller than 32 MB.");
            if (total is { } expected && data.Length + length > expected) throw new InvalidDataException("The library download size did not match. Please retry.");
            data.Write(buffer, 0, length);
            progress?.Report(new(data.Length, total));
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (total is { } expectedLength && data.Length != expectedLength) throw new EndOfStreamException("The library download was incomplete. Please retry.");
        progress?.Report(new(data.Length, total, IsDownloaded: true));
        // Parse off the UI thread so large libraries do not freeze the download sheet.
        ExcalidrawLibraryDocument document = await Task.Run(
            () => ExcalidrawLibraryDocument.Parse(Encoding.UTF8.GetString(data.GetBuffer(), 0, (int)data.Length)), cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        string name = Path.GetFileNameWithoutExtension(Uri.UnescapeDataString(uri.AbsolutePath));
        return new(Guid.NewGuid(), string.IsNullOrWhiteSpace(name) ? "Imported library" : name, document);
    }
}
