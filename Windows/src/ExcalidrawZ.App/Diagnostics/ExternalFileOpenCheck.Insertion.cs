#if DEBUG
using System.Text.Json;
using System.Text.Json.Nodes;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Storage.Documents;
using Windows.Graphics;
using Microsoft.UI.Xaml.Controls;

namespace ExcalidrawZ.App.Diagnostics;

internal static partial class ExternalFileOpenCheck
{
    private static async Task CheckAnnotationAndImageImportsAsync(string directory)
    {
        const string pngData = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVQIHWP4z8DwHwAFgAI/ScLbtAAAAABJRU5ErkJggg==";
        string pngPath = Path.Combine(directory, "External image.png");
        byte[] originalImage = Convert.FromBase64String(pngData); await File.WriteAllBytesAsync(pngPath, originalImage);
        var image = await ExternalImageDocument.ReadAsync(pngPath);
        if (image.Root.GetProperty("elements")[0].GetProperty("type").GetString() != "image" ||
            !(await File.ReadAllBytesAsync(pngPath)).SequenceEqual(originalImage)) throw new IOException("External PNG import changed its source.");
        string svgPath = Path.Combine(directory, "External image.svg");
        const string svg = "<svg xmlns='http://www.w3.org/2000/svg' width='80' height='40'><rect width='80' height='40'/></svg>";
        await File.WriteAllTextAsync(svgPath, svg);
        var svgDocument = await ExternalImageDocument.ReadAsync(svgPath);
        if (svgDocument.Root.GetProperty("elements")[0].GetProperty("width").GetInt32() != 80 || await File.ReadAllTextAsync(svgPath) != svg)
            throw new IOException("External SVG import lost its dimensions or changed its source.");

        JsonObject annotation;
        using (AuxiliaryCanvasWindow source = new("Annotation preparation check", null))
        {
            RectInt32 bounds = new(-32000, -32000, 800, 600);
            source.EnableScreenAnnotation(bounds, new() { Preferences = new(), CaptureRegion = new(20, 30, 80, 40),
                SaveAsync = _ => Task.FromResult<string?>(null), CaptureAsync = _ => throw new IOException("The check must not capture the desktop."),
                PreferencesChangedAsync = _ => Task.CompletedTask, PlacementChangedAsync = _ => Task.CompletedTask });
            source.AppWindow.IsShownInSwitchers = false; source.AppWindow.Show(false);
            try
            {
                await source.InitializeAsync(CancellationToken.None);
                var scene = JsonNode.Parse(ExcalidrawDocument.CreateEmpty().ToJson())!.AsObject();
                scene["appState"] = new JsonObject { ["scrollX"] = 0, ["scrollY"] = 0, ["zoom"] = new JsonObject { ["value"] = 1 }, ["viewBackgroundColor"] = "transparent" };
                await source.LoadAsync(scene, CancellationToken.None);
                var marks = await source.ConvertElementsAsync(new JsonArray(new JsonObject { ["id"] = "annotation-mark", ["type"] = "rectangle", ["x"] = 40, ["y"] = 40, ["width"] = 10, ["height"] = 10 }), CancellationToken.None);
                var sourceView = ((Grid)source.Content).Children.OfType<WebView2>().Single();
                await sourceView.ExecuteScriptAsync("window.excalidrawZHelper._api.updateScene(" + new JsonObject { ["elements"] = marks, ["captureUpdate"] = "IMMEDIATELY" }.ToJsonString() + ")");
                string beforePreparation = (await source.SnapshotAsync(CancellationToken.None)).ToJsonString();
                annotation = await source.CreateAnnotationDocumentAsync(new(originalImage, 1, 1, bounds), "image/png", "raw", CancellationToken.None);
                if ((await source.SnapshotAsync(CancellationToken.None)).ToJsonString() != beforePreparation) throw new IOException("Preparing an annotation changed its live scene.");
                if (!annotation["elements"]!.AsArray().OfType<JsonObject>().Any(element => element["type"]?.ToString() == "rectangle")) throw new IOException("Annotation preparation omitted the marks.");
            }
            finally { source.Close(); }
        }
        JsonObject target = JsonNode.Parse(svgDocument.ToJson())!.AsObject();
        target["appState"] = new JsonObject { ["viewBackgroundColor"] = "#ffffff", ["scrollX"] = 17, ["scrollY"] = -21, ["zoom"] = new JsonObject { ["value"] = 0.5 } };
        string before = target.ToJsonString();
        var first = await AuxiliaryCanvasWindow.InsertAnnotationOffscreenAsync(target, annotation, CancellationToken.None);
        var second = await AuxiliaryCanvasWindow.InsertAnnotationOffscreenAsync(first, annotation, CancellationToken.None);
        if (target.ToJsonString() != before || second["elements"]!.AsArray().Count <= first["elements"]!.AsArray().Count)
            throw new IOException("Annotation insertion overwrote the original drawing or previous capture.");
        if (second["appState"]!.ToJsonString() != target["appState"]!.ToJsonString()) throw new IOException("Insertion changed the destination camera.");
        var elements = second["elements"]!.AsArray().OfType<JsonObject>().ToArray();
        if (elements.Select(element => element["id"]!.ToString()).Distinct().Count() != elements.Length) throw new IOException("Repeated insertion reused element IDs.");
        var frames = elements.Where(element => element["type"]?.ToString() == "frame").ToArray();
        if (frames.Length != 2 || frames[0]["x"]!.GetValue<double>() == frames[1]["x"]!.GetValue<double>() && frames[0]["y"]!.GetValue<double>() == frames[1]["y"]!.GetValue<double>())
            throw new IOException("Repeated captures were not tiled into separate frames.");
        foreach (var element in elements.Where(element => element["type"]?.ToString() == "image"))
            if (second["files"]![element["fileId"]!.ToString()] is null) throw new IOException("Insertion lost image resources.");

        // Exercise the same protected writer used by annotation saves, entirely in the test directory.
        string destination = Path.Combine(directory, "Locked annotation target.excalidraw");
        using ProtectedDocumentStore writer = new(new AtomicFileDocumentStore());
        await writer.WriteTextAsync(destination, target.ToJsonString());
        string key = LockedContentEnvelope.GenerateRecoveryKey();
        await writer.LockAsync(destination, key, (_, _) => Task.CompletedTask); await writer.UnlockAsync(destination, key);
        var original = await writer.ReadAsync(destination);
        await DocumentFileAccess.EnsureUnchangedAsync(destination, original.Version);
        await writer.WriteTextAsync(destination, second.ToJsonString());
        if (!LockedContentEnvelope.IsLocked(await File.ReadAllBytesAsync(destination))) throw new IOException("Saving an annotation removed file protection.");
        if (JsonNode.Parse(System.Text.Encoding.UTF8.GetString((await writer.ReadAsync(destination)).Content))!["elements"]!.AsArray().Count != elements.Length)
            throw new IOException("The protected destination lost inserted content.");
    }
}
#endif
