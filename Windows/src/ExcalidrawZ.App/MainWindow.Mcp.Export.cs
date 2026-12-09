using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ExcalidrawZ.App.Views;
using ExcalidrawZ.Domain.Documents;
using Microsoft.UI.Xaml;
using Windows.Graphics;
using WinRT.Interop;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private async Task<JsonObject> ExportMcpDrawingAsync(string path, string context, JsonObject args, CancellationToken token)
    {
        string kind = RequiredAi(args, "kind");
        string format = kind switch
        {
            "image" => args["format"]?.GetValue<string>() ?? "png",
            "pdf" => "pdf",
            "file" => "excalidraw",
            _ => throw new ArgumentException("Choose image, file or PDF export."),
        };
        if (kind == "image" && format is not ("png" or "svg")) throw new ArgumentException("Choose PNG or SVG.");
        string theme = args["color_scheme"]?.GetValue<string>() ?? "light";
        if (theme is not ("light" or "dark")) throw new ArgumentException("Choose a light or dark color scheme.");
        bool background = args["with_background"]?.GetValue<bool>() ?? true;
        bool editable = kind == "image" && args["editable"]?.GetValue<bool>() == true;
        int scale = format == "png" ? args["export_scale"]?.GetValue<int>() ?? 1 : 1;
        if (scale is < 1 or > 3) throw new ArgumentException("Choose PNG export scale 1, 2 or 3.");

        JsonObject snapshot = await AiSnapshotAsync(path, context, token);
        await EnsureMcpCanvasAsync(path, context, token);
        string name = Path.GetFileNameWithoutExtension(path);
        byte[] bytes;
        if (kind == "file")
        {
            bytes = Encoding.UTF8.GetBytes(snapshot.ToJsonString());
        }
        else
        {
            JsonElement result = await RequestDrawingExportAsync(context, new
            {
                contextId = context, document = snapshot, format = kind == "pdf" ? "svg" : format,
                theme, withBackground = background, embedScene = editable, scale,
            }, token);
            bytes = format switch
            {
                "png" => Convert.FromBase64String(result.GetProperty("blobData").GetString()!),
                "svg" => Encoding.UTF8.GetBytes(result.GetProperty("svg").GetString()!),
                _ => await CreateMcpPdfAsync(name, result.GetProperty("svg").GetString()!, token),
            };
        }
        await EnsureMcpCanvasAsync(path, context, token);
        if (bytes.Length > 32 * 1024 * 1024) throw new IOException("The export exceeds the MCP attachment size limit.");
        string mimeType = format switch
        {
            "png" => "image/png", "svg" => "image/svg+xml", "pdf" => "application/pdf", _ => "application/json",
        };
        string extension = editable ? $".excalidraw.{format}" : "." + format;
        return new()
        {
            ["message"] = "Exported the current drawing.", ["kind"] = kind, ["format"] = format,
            ["fileName"] = name + extension, ["mimeType"] = mimeType, ["sizeBytes"] = bytes.Length,
            ["elementCount"] = snapshot["elements"]?.AsArray().Count(item => item?["isDeleted"]?.GetValue<bool>() != true) ?? 0,
            ["uri"] = $"resource://excalidrawz/canvas/{Guid.NewGuid():N}{extension}",
            ["artifactData"] = Convert.ToBase64String(bytes),
        };
    }

    internal static async Task<byte[]> CreateMcpPdfAsync(string name, string svg, CancellationToken token)
    {
        Window window = new();
        DrawingExportView renderer = new(name, collaboration: false);
        try
        {
            using ScreenAnnotationPresentation concealed = new(WindowNative.GetWindowHandle(window));
            renderer.ShowRoute(DrawingExportRoute.Pdf);
            window.Content = renderer;
            window.AppWindow.IsShownInSwitchers = false;
            window.AppWindow.MoveAndResize(new RectInt32(-32000, -32000, 640, 480));
            window.AppWindow.Show(false);
            return await renderer.CreatePdfAsync(svg, DrawingPdfOptions.OriginalDrawing, token);
        }
        finally
        {
            try { await renderer.CloseAsync(); }
            finally { window.Close(); }
        }
    }
}
