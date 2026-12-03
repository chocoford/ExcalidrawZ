using System.Reflection;

namespace ExcalidrawZ.Canvas.Hosting;

internal static class CanvasBridgeBootstrap
{
    private const string ResourceName = "ExcalidrawZ.Canvas.Hosting.canvas-bridge.js";
    private static readonly Lazy<string> ScriptSource = new(LoadScript);

    public static string Script => ScriptSource.Value;

    private static string LoadScript() => ReadScript("ExcalidrawZ.Canvas.Hosting.canvas-viewer.js") + "\n" + ReadScript(ResourceName);

    private static string ReadScript(string resourceName)
    {
        Assembly assembly = typeof(CanvasBridgeBootstrap).Assembly;
        using Stream stream = assembly.GetManifestResourceStream(resourceName) ??
            throw new InvalidOperationException(
                $"The embedded canvas bridge resource '{resourceName}' was not found.");
        using StreamReader reader = new(stream);
        return reader.ReadToEnd();
    }
}
