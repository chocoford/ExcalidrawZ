namespace ExcalidrawZ.App;

internal static class AppProfile
{
#if DEBUG
    internal const string Name = "ExcalidrawZ.Dev";
    internal const string DisplayName = "ExcalidrawZ Debug";
    internal static bool IsDevelopment => true;
#else
    internal const string Name = "ExcalidrawZ";
    internal const string DisplayName = "ExcalidrawZ";
    internal static bool IsDevelopment => false;
#endif

    internal static string DataRoot { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Name);

    internal static string WebViewDataPath { get; } = Path.Combine(DataRoot, "WebView2");
}
