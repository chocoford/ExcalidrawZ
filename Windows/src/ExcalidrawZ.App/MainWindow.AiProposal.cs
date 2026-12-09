using System.Text.Json.Nodes;
using ExcalidrawZ.Storage.AI;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private const string AiProposalKind = "excalidrawz.aiProposal.v1";
    private AuxiliaryCanvasWindow? aiProposalPreview;

    private sealed class AiProposalTurn(MainWindow owner) : IDisposable
    {
        private AiProposalCanvas? sandbox;

        internal async Task<JsonObject> ExecuteAsync(string name, JsonObject arguments, CancellationToken token)
        {
            sandbox ??= await AiProposalCanvas.CreateAsync(owner.RootGrid, token);
            if (name == "navigate_canvas") return await sandbox.NavigateAsync(arguments, token);
            bool dryRun = name == "adjust_elements" && arguments["dryRun"]?.GetValue<bool>() == true;
            var result = await sandbox.ApplyAsync(owner.DrawingAiOperations(name, arguments), dryRun, token);
            result["message"] = dryRun ? "Proposal changes validated." : "Drawing proposal updated. The original canvas was not changed.";
            if (dryRun) return result;
            var document = await sandbox.SnapshotAsync(token);
            int count = document["elements"]?.AsArray().Count(item => item?["isDeleted"]?.GetValue<bool>() != true) ?? 0;
            if (count > 0) result["proposal"] = new JsonObject { ["kind"] = AiProposalKind, ["file"] = document, ["elementCount"] = count };
            return result;
        }

        public void Dispose() => sandbox?.Dispose();
    }

    private static readonly HashSet<string> ProposalCanvasTools = new(["adjust_elements", "insert_math", "navigate_canvas"], StringComparer.Ordinal);
    private static readonly HashSet<string> NoFileContextTools = new(["get_current_file", "file_access_status", "calculator", "datetime",
        "final_answer", "read_me", "web_search", "web_fetch"], StringComparer.Ordinal);

    private async Task ShowOrApplyAiProposalAsync(JsonObject artifact, bool apply)
    {
        if (!aiRunning.IsCompleted || securityLockedConversationId is not null || systemSessionLocked ||
            artifact["kind"]?.GetValue<string>() != AiProposalKind || artifact["file"] is not JsonObject scene) return;
        if (!apply)
        {
            aiProposalPreview?.Close();
            AuxiliaryCanvasWindow preview = new(AppText.Get("AiProposalTitle"), null);
            aiProposalPreview = preview;
            preview.Closed += (_, _) => { if (aiProposalPreview == preview) aiProposalPreview = null; };
            preview.Activate();
            try
            {
                await preview.InitializeAsync(securityAccessCancellation.Token);
                await preview.LoadAsync(scene, securityAccessCancellation.Token);
            }
            catch { if (!preview.IsClosed) preview.Close(); throw; }
            return;
        }

        if (CurrentInsertContext is not { } context)
            throw new InvalidOperationException(AppText.Get("OpenADrawingFirst_8418aa2"));
        var elements = scene["elements"]?.AsArray().Where(item => item?["isDeleted"]?.GetValue<bool>() != true).Select(item => item?.DeepClone()).ToArray() ?? [];
        if (elements.Length == 0) return;
        await InsertContentAsync(context, new JsonObject
        {
            ["kind"] = "libraryItem", ["elements"] = new JsonArray(elements), ["files"] = scene["files"]?.DeepClone(),
        }, securityAccessCancellation.Token);
    }
}
