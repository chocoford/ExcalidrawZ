using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using ExcalidrawZ.Storage.Viewer;

namespace ExcalidrawZ.App;

internal static class ViewerRuntime
{
    private static string Identity => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Environment.UserName + "|" + AppContext.BaseDirectory.ToUpperInvariant())))[..20];
    internal static string HubName => "ExcalidrawZ.Viewer." + Identity;
    internal static string EditorName => HubName + ".editor." + Environment.ProcessId;
    internal static string Registry => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ExcalidrawZ", "viewer", Identity);
    internal static string Registration => Path.Combine(Registry, Environment.ProcessId + ".peer");
    internal static async Task DiscoverEditorsAsync()
    {
        Directory.CreateDirectory(Registry);
        foreach (string file in Directory.EnumerateFiles(Registry, "*.peer"))
        {
            if (!int.TryParse(Path.GetFileNameWithoutExtension(file), out int pid)) continue;
            try
            {
                using var process = Process.GetProcessById(pid); if (process.HasExited) { File.Delete(file); continue; }
                await using var connection = await ViewerPipe.ConnectAsync(HubName + ".editor." + pid);
                if (connection is null) continue;
                // Await a receipt instead of closing a queued announcement before it has been written.
                TaskCompletionSource ack = new(TaskCreationOptions.RunContinuationsAsynchronously);
                connection.Received += message => { if (message.Kind == "received") ack.TrySetResult(); };
                connection.Start(); connection.Send(ViewerMessage.Create("viewer-ready", new { }));
                await ack.Task.WaitAsync(TimeSpan.FromSeconds(2));
            }
            catch (Exception error) when (error is IOException or ArgumentException or TimeoutException) { }
        }
    }
}
