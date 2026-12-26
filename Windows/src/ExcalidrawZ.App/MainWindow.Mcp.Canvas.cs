using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ExcalidrawZ.Canvas.Bridge;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private async Task<JsonObject> SetAutomationCanvasPreferencesAsync(string path, string context, JsonObject args, bool mcp, CancellationToken token)
    {
        foreach (var (key, node) in args)
        {
            bool valid = node is JsonValue value && key switch
            {
                "gridModeEnabled" or "isMidpointSnappingEnabled" or "objectsSnapModeEnabled" or "stats" or "viewModeEnabled" or "zenModeEnabled" =>
                    value.TryGetValue<bool>(out _),
                "bindingPreference" => value.TryGetValue<string>(out string? binding) && binding is "enabled" or "disabled",
                "boxSelectionMode" => value.TryGetValue<string>(out string? mode) && mode is "contain" or "overlap",
                "preferredSelectionTool" => value.TryGetValue<string>(out string? tool) && tool is "selection" or "lasso",
                "theme" => value.TryGetValue<string>(out string? theme) && theme is "light" or "dark",
                "viewBackgroundColor" => value.TryGetValue<string>(out string? color) && Regex.IsMatch(color, @"\A#(?:[0-9a-fA-F]{3}|[0-9a-fA-F]{6}|[0-9a-fA-F]{8})\z"),
                _ => false,
            };
            if (!valid) throw new ArgumentException($"Invalid canvas preference: {key}.");
        }

        await documentTransitionGate.WaitAsync(token);
        try
        {
            if (mcp) await EnsureMcpCanvasAsync(path, context, token, write: true);
            else await EnsureAiFileAllowedAsync(path, token);
            EnsureAiCanvasTarget(path, context, token);
            JsonElement reply = await canvasHost!.Client.RequestAsync(
                BridgeMessage.Create(BridgeEvents.SetCanvasPreferences, new { contextId = context, preferences = args }),
                BridgeEvents.CanvasPreferencesChanged, TimeSpan.FromSeconds(10), token);
            EnsureAiCanvasTarget(path, context, token);
            JsonObject result = new() { ["preferences"] = JsonNode.Parse(reply.GetProperty("preferences").GetRawText()) };
            if (!mcp) result["message"] = "Canvas preferences updated";
            return result;
        }
        finally { documentTransitionGate.Release(); }
    }

    private JsonObject CreateMcpMathOperation(JsonObject args)
    {
        string mode = RequiredAi(args, "mode");
        JsonObject request = new() { ["workspace"] = mode };
        string? color = args["color"]?.GetValue<string>();
        if (mode == "formula")
        {
            request["source"] = args["latex"]?.GetValue<string>() ?? RequiredAi(args, "expression");
            request["color"] = color ?? (GetEffectiveTheme() == "dark" ? "#dee2e6" : "#1e1e1e");
        }
        else if (mode == "function")
        {
            string[] plotColors = ["#4e61ff", "#e64980", "#0ca678", "#f08c00"];
            JsonArray input = args["expressions"]?.AsArray() ??
                new JsonArray(new JsonObject { ["expression"] = RequiredAi(args, "expression"), ["color"] = color });
            request["expressions"] = new JsonArray(input.Select((node, index) => (JsonNode)new JsonObject
            {
                ["expression"] = RequiredAi(node!.AsObject(), "expression"),
                ["colorHex"] = node["color_hex"]?.GetValue<string>() ?? node["color"]?.GetValue<string>() ?? plotColors[index % plotColors.Length],
            }).ToArray());
            request["xMin"] = args["x_min"]?.GetValue<double>() ?? -10;
            request["xMax"] = args["x_max"]?.GetValue<double>() ?? 10;
            request["yMin"] = args["y_min"]?.GetValue<double>() ?? -10;
            request["yMax"] = args["y_max"]?.GetValue<double>() ?? 10;
            request["xLabel"] = args["x_label"]?.GetValue<string>() ?? "x";
            request["yLabel"] = args["y_label"]?.GetValue<string>() ?? "y";
            request["showGrid"] = args["show_grid"]?.GetValue<bool>() ?? true;
            string? background = args["background_color"]?.GetValue<string>();
            request["backgroundColor"] = background == "transparent" ? null : background;
        }
        else throw new ArgumentException("Choose formula or function mode.");

        return new()
        {
            ["op"] = "math", ["math"] = request, ["position"] = args["position"]?.DeepClone(),
            ["width"] = args["width"]?.DeepClone(), ["height"] = args["height"]?.DeepClone(),
            ["focus"] = args["focus"]?.GetValue<bool>() ?? true,
        };
    }

    private async Task EnsureMcpCanvasAsync(string path, string context, CancellationToken token, bool write = false)
    {
        await EnsureAiFileAllowedAsync(path, token);
        if (!string.Equals(path, currentDocumentPath, StringComparison.OrdinalIgnoreCase) || context != CurrentInsertContext)
            throw new InvalidOperationException("The active drawing changed.");
        if (write && (!aiRunning.IsCompleted || currentCollaborationRoom is not null))
            throw new InvalidOperationException("Wait for AI Chat to finish and use a regular drawing before editing through MCP.");
    }
}
