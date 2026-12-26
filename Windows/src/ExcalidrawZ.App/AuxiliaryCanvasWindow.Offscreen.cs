using System.Text.Json.Nodes;
using ExcalidrawZ.Canvas.Bridge;
using Windows.Graphics;

namespace ExcalidrawZ.App;

public sealed partial class AuxiliaryCanvasWindow
{
    // Owns a separate core so insertion cannot change the live annotation or the target's undo stack.
    internal static async Task<JsonObject> InsertAnnotationOffscreenAsync(JsonObject target, JsonObject annotation, CancellationToken token)
    {
        using AuxiliaryCanvasWindow editor = new("Preparing annotation", null);
        using ScreenAnnotationPresentation concealed = new(editor.NativeHandle);
        editor.AppWindow.IsShownInSwitchers = false;
        editor.AppWindow.MoveAndResize(new RectInt32(-32000, -32000, 960, 680));
        editor.AppWindow.Show(false);
        try
        {
            await editor.InitializeAsync(token);
            await editor.LoadAsync(target, token);
            await editor.host.Client.RequestAsync(BridgeMessage.Create(BridgeEvents.InsertScreenAnnotation,
                new { contextId = editor.contextId, document = annotation }), BridgeEvents.ScreenAnnotationInserted, TimeSpan.FromSeconds(30), token);
            JsonObject result = await editor.SnapshotAsync(token);
            // The helper focuses the inserted frame. Persist the target's original camera/preferences.
            result["appState"] = target["appState"]?.DeepClone();
            return result;
        }
        finally { editor.Close(); }
    }
}
