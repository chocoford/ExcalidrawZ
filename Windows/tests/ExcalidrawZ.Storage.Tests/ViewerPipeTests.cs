using ExcalidrawZ.Storage.Viewer;
using Microsoft.VisualStudio.TestTools.UnitTesting;
namespace ExcalidrawZ.Storage.Tests;
[TestClass]
public sealed class ViewerPipeTests
{
    [TestMethod]
    public async Task ViewerRelaySupportsIndependentEditorsAckAndReconnect()
    {
        string name = "ExcalidrawZ.Viewer.Test." + Guid.NewGuid().ToString("N");
        await using ViewerPipeServer server = new(name);
        TaskCompletionSource received = new(TaskCreationOptions.RunContinuationsAsynchronously);
        server.Connected += pipe => pipe.Received += message =>
        {
            if (message.Kind == "scene") { received.TrySetResult(); pipe.Send(new("ack", message.Payload)); }
        };
        server.Start();
        await using var first = await ViewerPipe.ConnectAsync(name) ?? throw new IOException("Missing relay.");
        TaskCompletionSource ack = new(TaskCreationOptions.RunContinuationsAsynchronously);
        first.Received += message => { if (message.Kind == "ack" && message.Payload.GetProperty("sequence").GetInt32() == 12) ack.TrySetResult(); };
        first.Start(); first.Send(ViewerMessage.Create("scene", new { sequence = 12 }));
        await received.Task.WaitAsync(TimeSpan.FromSeconds(5)); await ack.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await using var second = await ViewerPipe.ConnectAsync(name) ?? throw new IOException("Missing second editor.");
        TaskCompletionSource secondAck = new(TaskCreationOptions.RunContinuationsAsynchronously);
        second.Received += message => { if (message.Kind == "ack") secondAck.TrySetResult(); };
        second.Start(); second.Send(ViewerMessage.Create("scene", new { sequence = 1 }));
        await secondAck.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await first.DisposeAsync();
        TaskCompletionSource survivor = new(TaskCreationOptions.RunContinuationsAsynchronously);
        second.Received += message => { if (message.Kind == "ack") survivor.TrySetResult(); };
        second.Send(ViewerMessage.Create("scene", new { sequence = 2 })); await survivor.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }
}
