using System.Globalization;
using Microsoft.Windows.ApplicationModel.Resources;

namespace ExcalidrawZ.App;

internal static class AppText
{
    private static readonly Lazy<ResourceLoader> Loader = new(() =>
        new ResourceLoader(Path.Combine(AppContext.BaseDirectory, "ExcalidrawZ.App.pri")));

    internal static string Get(string key) => Loader.Value.GetString(key);

    internal static string Format(string key, params object?[] arguments) =>
        string.Format(CultureInfo.CurrentCulture, Get(key), arguments);

    internal static string Language => Get("AppLocale");
    internal static string CanvasLanguage => Get("CanvasLocale");
}
