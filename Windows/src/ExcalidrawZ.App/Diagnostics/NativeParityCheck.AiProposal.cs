#if DEBUG
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Graphics;

namespace ExcalidrawZ.App.Diagnostics;

internal static partial class NativeParityCheck
{
    internal static async Task CheckAiProposalIsolationAsync()
    {
        string output = Path.Combine(AppContext.BaseDirectory, "ai-proposal-check.json");
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(35));
        Window? window = null;
        AiProposalCanvas? original = null, proposal = null;
        object report;
        try
        {
            await File.WriteAllTextAsync(output, """{"success":false,"stage":"initialize original canvas"}""");
            Grid root = new();
            window = new Window { Content = root };
            window.AppWindow.MoveAndResize(new RectInt32(-32000, -32000, 960, 680));
            window.AppWindow.Show(false);
            original = await AiProposalCanvas.CreateAsync(root, deadline.Token);
            await File.WriteAllTextAsync(output, """{"success":false,"stage":"initialize proposal canvas"}""");
            proposal = await AiProposalCanvas.CreateAsync(root, deadline.Token);
            JsonArray draw = [new JsonObject
            {
                ["op"] = "add", ["elements"] = new JsonArray(new JsonObject
                {
                    ["id"] = "proposal-only", ["type"] = "rectangle", ["x"] = 0, ["y"] = 0, ["width"] = 80, ["height"] = 60,
                }),
            }];
            await proposal.ApplyAsync(draw, dryRun: true, deadline.Token);
            var dryRun = await proposal.SnapshotAsync(deadline.Token);
            Check(dryRun["elements"] is JsonArray { Count: 0 }, "Proposal dry run changed the scene.");
            await proposal.ApplyAsync(draw, dryRun: false, deadline.Token);
            var proposed = await proposal.SnapshotAsync(deadline.Token);
            var untouched = await original.SnapshotAsync(deadline.Token);
            Check(proposed["elements"] is JsonArray { Count: 1 } && untouched["elements"] is JsonArray { Count: 0 },
                "Proposal changes escaped the independent canvas.");
            report = new { success = true };
        }
        catch (Exception exception) { report = new { success = false, error = exception.ToString() }; }
        try { await File.WriteAllTextAsync(output, JsonSerializer.Serialize(report)); }
        finally { proposal?.Dispose(); original?.Dispose(); window?.Close(); }
    }
}
#endif
