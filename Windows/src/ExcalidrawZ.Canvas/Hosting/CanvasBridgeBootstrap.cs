using System.Reflection;

namespace ExcalidrawZ.Canvas.Hosting;

internal static class CanvasBridgeBootstrap
{
    private const string ResourceName = "ExcalidrawZ.Canvas.Hosting.canvas-bridge.js";
    private static readonly Lazy<string> ScriptSource = new(LoadScript);

    public static string Script => ScriptSource.Value;

    private static string LoadScript()
    {
        Assembly assembly = typeof(CanvasBridgeBootstrap).Assembly;
        using Stream stream = assembly.GetManifestResourceStream(ResourceName) ??
            throw new InvalidOperationException(
                $"The embedded canvas bridge resource '{ResourceName}' was not found.");
        using StreamReader reader = new(stream);
        return reader.ReadToEnd();
    }
}
