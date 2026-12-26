using System.Net;
using System.Text;
using System.Text.Json;
using ExcalidrawZ.Domain.Libraries;
using ExcalidrawZ.Storage.Libraries;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExcalidrawZ.Storage.Tests;

[TestClass]
public sealed class CanvasLibraryDownloaderTests
{
    private static readonly Uri LibraryUri = new("https://libraries.excalidraw.com/libraries/artist/stick-figures.excalidrawlib");
    private static readonly byte[] LibraryBytes = Encoding.UTF8.GetBytes("""
        {"type":"excalidrawlib","version":2,"libraryItems":[
          {"id":"stick","name":"Stick man","elements":[
            {"id":"shape","type":"rectangle","x":0,"y":0,"width":40,"height":40}]}]}
        """);

    [TestMethod]
    public async Task DownloadReportsRealProgressAndParsesTheLibrary()
    {
        using TestContent content = new(new ChunkedStream(LibraryBytes)) { Headers = { ContentLength = LibraryBytes.Length } };
        using ResponseHandler handler = new(content);
        using HttpClient client = new(handler);
        RecordingProgress progress = new();
        CanvasLibrary library = await new CanvasLibraryDownloader(client).DownloadAsync(LibraryUri, progress);

        Assert.AreEqual("stick-figures", library.Name);
        Assert.AreEqual("Stick man", library.Document.Items.Single().Name);
        Assert.AreEqual("https://raw.githubusercontent.com/excalidraw/excalidraw-libraries/main/libraries/artist/stick-figures.excalidrawlib", handler.RequestUri!.AbsoluteUri);
        Assert.AreEqual("ExcalidrawZ", handler.UserAgent);
        Assert.AreEqual("application/json", handler.Accept);
        Assert.IsTrue(progress.Values.Any(value => value.Percentage is > 0 and < 100));
        Assert.IsTrue(progress.Values.Zip(progress.Values.Skip(1)).All(pair => pair.First.BytesReceived <= pair.Second.BytesReceived));
        Assert.AreEqual(LibraryBytes.Length, progress.Values[^1].BytesReceived);
        Assert.AreEqual(100d, progress.Values[^1].Percentage);
        Assert.IsTrue(progress.Values[^1].IsDownloaded);
    }

    [TestMethod]
    public async Task UnknownContentLengthKeepsProgressIndeterminate()
    {
        using TestContent content = new(new ChunkedStream(LibraryBytes));
        using ResponseHandler handler = new(content);
        using HttpClient client = new(handler);
        RecordingProgress progress = new();
        await new CanvasLibraryDownloader(client).DownloadAsync(LibraryUri, progress);

        Assert.IsTrue(progress.Values.All(value => value.TotalBytes is null && value.Percentage is null));
        Assert.AreEqual(LibraryBytes.Length, progress.Values[^1].BytesReceived);
        Assert.IsTrue(progress.Values[^1].IsDownloaded);
    }

    [TestMethod]
    public async Task OversizedDeclaredLengthIsRejectedBeforeReadingTheBody()
    {
        using TestContent content = new(new MemoryStream(LibraryBytes)) { Headers = { ContentLength = ExcalidrawLibraryDocument.MaxFileBytes + 1L } };
        using ResponseHandler handler = new(content);
        using HttpClient client = new(handler);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => new CanvasLibraryDownloader(client).DownloadAsync(LibraryUri));
        Assert.IsFalse(content.StreamRequested);
    }

    [TestMethod]
    public async Task UnknownLengthStillEnforcesTheStreamingLimit()
    {
        using TestContent content = new(new MemoryStream(new byte[ExcalidrawLibraryDocument.MaxFileBytes + 1]));
        using ResponseHandler handler = new(content);
        using HttpClient client = new(handler);
        RecordingProgress progress = new();
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => new CanvasLibraryDownloader(client).DownloadAsync(LibraryUri, progress));
        Assert.IsTrue(progress.Values.All(value => value.BytesReceived <= ExcalidrawLibraryDocument.MaxFileBytes && !value.IsDownloaded));
    }

    [TestMethod]
    [DataRow(-1)]
    [DataRow(1)]
    public async Task MismatchedLengthDoesNotBecomeAnImport(int difference)
    {
        using TestContent content = new(new ChunkedStream(LibraryBytes)) { Headers = { ContentLength = LibraryBytes.Length + difference } };
        using ResponseHandler handler = new(content);
        using HttpClient client = new(handler);
        RecordingProgress progress = new();
        if (difference < 0)
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => new CanvasLibraryDownloader(client).DownloadAsync(LibraryUri, progress));
        else
            await Assert.ThrowsExactlyAsync<EndOfStreamException>(() => new CanvasLibraryDownloader(client).DownloadAsync(LibraryUri, progress));
        Assert.IsFalse(progress.Values.Any(value => value.IsDownloaded));
    }

    [TestMethod]
    public async Task ForbiddenResponseIsActionableAndDoesNotReadTheBody()
    {
        using TestContent content = new(new MemoryStream(LibraryBytes));
        using ResponseHandler handler = new(content, HttpStatusCode.Forbidden);
        using HttpClient client = new(handler);
        var error = await Assert.ThrowsExactlyAsync<HttpRequestException>(() => new CanvasLibraryDownloader(client).DownloadAsync(LibraryUri));
        Assert.AreEqual(HttpStatusCode.Forbidden, error.StatusCode);
        StringAssert.Contains(error.Message, "HTTP 403");
        Assert.IsFalse(content.StreamRequested);
    }

    [TestMethod]
    public async Task InvalidJsonDoesNotBecomeAnImport()
    {
        using TestContent content = new(new MemoryStream(Encoding.UTF8.GetBytes("<html>Security checkpoint</html>")));
        using ResponseHandler handler = new(content);
        using HttpClient client = new(handler);
        await Assert.ThrowsAsync<JsonException>(() => new CanvasLibraryDownloader(client).DownloadAsync(LibraryUri));
    }

    [TestMethod]
    public async Task ClosingDuringStreamingCancelsTheDownload()
    {
        using BlockingStream stream = new();
        using TestContent content = new(stream);
        using ResponseHandler handler = new(content);
        using HttpClient client = new(handler);
        using CancellationTokenSource cancellation = new();
        RecordingProgress progress = new();
        Task<CanvasLibrary> download = new CanvasLibraryDownloader(client).DownloadAsync(LibraryUri, progress, cancellation.Token);
        await stream.ReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await cancellation.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => download);
        Assert.IsFalse(progress.Values.Any(value => value.IsDownloaded));
    }

    [TestMethod]
    public async Task AFailedDownloadCanBeRetriedWithAFreshRequest()
    {
        using TestContent content = new(new ChunkedStream(LibraryBytes));
        using ResponseHandler handler = new(content, HttpStatusCode.ServiceUnavailable);
        using HttpClient client = new(handler);
        CanvasLibraryDownloader downloader = new(client);
        await Assert.ThrowsExactlyAsync<HttpRequestException>(() => downloader.DownloadAsync(LibraryUri));
        handler.Status = HttpStatusCode.OK;
        CanvasLibrary library = await downloader.DownloadAsync(LibraryUri);
        Assert.AreEqual(2, handler.RequestCount);
        Assert.AreEqual(1, library.Document.Items.Count);
    }

    private sealed class RecordingProgress : IProgress<LibraryDownloadProgress>
    {
        public List<LibraryDownloadProgress> Values { get; } = [];
        public void Report(LibraryDownloadProgress value) => Values.Add(value);
    }

    private sealed class ResponseHandler(HttpContent content, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public Uri? RequestUri { get; private set; }
        public string? UserAgent { get; private set; }
        public string? Accept { get; private set; }
        public int RequestCount { get; private set; }
        public HttpStatusCode Status { get; set; } = status;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RequestCount++;
            RequestUri = request.RequestUri;
            UserAgent = request.Headers.UserAgent.ToString();
            Accept = request.Headers.Accept.ToString();
            return Task.FromResult(new HttpResponseMessage(Status) { Content = Status == HttpStatusCode.OK ? content : new StringContent("Unavailable") });
        }
    }

    private sealed class TestContent(Stream stream) : HttpContent
    {
        public bool StreamRequested { get; private set; }
        protected override bool TryComputeLength(out long length) { length = 0; return false; }
        protected override Task SerializeToStreamAsync(Stream destination, TransportContext? context) => stream.CopyToAsync(destination);
        protected override Task<Stream> CreateContentReadStreamAsync()
        {
            StreamRequested = true;
            return Task.FromResult(stream);
        }
        protected override Task<Stream> CreateContentReadStreamAsync(CancellationToken cancellationToken) => CreateContentReadStreamAsync();
        protected override void Dispose(bool disposing) { if (disposing) stream.Dispose(); base.Dispose(disposing); }
    }

    private sealed class ChunkedStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            base.ReadAsync(buffer[..Math.Min(buffer.Length, 17)], cancellationToken);
    }

    private sealed class BlockingStream : MemoryStream
    {
        public TaskCompletionSource ReadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ReadStarted.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }
    }
}
