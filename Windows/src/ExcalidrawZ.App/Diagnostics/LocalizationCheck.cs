#if DEBUG
using System.Text.Json;
using System.Text.RegularExpressions;
using ExcalidrawZ.App.Views;
using ExcalidrawZ.Canvas.Bridge;
using ExcalidrawZ.Canvas.Hosting;
using ExcalidrawZ.Domain.Documents;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Graphics;
using WinRT.Interop;

namespace ExcalidrawZ.App.Diagnostics;

internal static class LocalizationCheck
{
    private const string SwitchPrefix = "--verify-localization-";
    internal static string? Language => Environment.GetCommandLineArgs()
        .Where(argument => argument.StartsWith(SwitchPrefix, StringComparison.Ordinal))
        .Select(argument => argument[SwitchPrefix.Length..])
        .FirstOrDefault(value => Regex.IsMatch(value, @"\A[a-z]{2}(?:-[A-Za-z]{2,4})?\z"));

    internal static async Task RunAsync()
    {
        Window window = new();
        object result;
        try
        {
            using ScreenAnnotationPresentation concealed = new(WindowNative.GetWindowHandle(window));
            window.AppWindow.IsShownInSwitchers = false;
            window.AppWindow.MoveAndResize(new RectInt32(-32000, -32000, 960, 680));
            var whatsNew = new WhatsNewView();
            var sections = (StackPanel)((ScrollViewer)whatsNew.Content).Content;
            var notice = sections.Children.OfType<InfoBar>().Single();
            if (!notice.IsOpen || notice.IsClosable || notice.Title != AppText.Get("WhatsNewUnofficialAppTitle") ||
                notice.Message != AppText.Get("WhatsNewUnofficialAppStatement"))
                throw new InvalidOperationException("What's New did not show its localized unofficial-client notice.");

            var export = new DrawingExportView("test", collaboration: false);
            try
            {
                window.Content = export;
                window.AppWindow.Show(false);
                string? xamlTitle = (export.FindName("Heading") as TextBlock)?.Text;
                string? xamlFileName = (export.FindName("FileNameBox") as TextBox)?.Header as string;
                string? xamlBack = (export.FindName("BackButton") as Button) is { } button ? ToolTipService.GetToolTip(button) as string : null;
                string expectedTitle = Language switch { "zh-Hans" => "导出", "zh-Hant" => "匯出", "en-US" => "Export", _ => AppText.Get("Export") };
                if (xamlTitle != expectedTitle || xamlFileName != AppText.Get("FileName") || xamlBack != AppText.Get("Back") ||
                    AppText.Get("Export") != expectedTitle || AppText.Language != Language)
                    throw new InvalidOperationException($"Localized XAML, native resources and canvas locale disagree: {xamlTitle}, {AppText.Get("Export")}, {AppText.CanvasLanguage}.");
            }
            finally { await export.CloseAsync(); }

            WebView2 web = new();
            window.Content = web;
            using WebViewCanvasHost host = new(web);
            TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
            host.MessageReceived += (_, message) =>
            {
                if (message.EventName == BridgeEvents.CanvasReady) ready.TrySetResult();
            };
            await host.InitializeAsync(Path.Combine(AppContext.BaseDirectory, "CanvasContent"), port: 0, language: AppText.CanvasLanguage);
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(15));
            string script = """
                (() => ({
                  route: new URL(location.href).searchParams.get('lng'),
                  locale: document.documentElement.lang,
                  persisted: localStorage.getItem('i18nextLng'),
                }))()
                """;
            var state = JsonSerializer.Deserialize<JsonElement>(await web.CoreWebView2.ExecuteScriptAsync(script));
            if (state.GetProperty("route").GetString() != AppText.CanvasLanguage || state.GetProperty("locale").GetString() != AppText.CanvasLanguage ||
                state.GetProperty("persisted").GetString() != AppText.CanvasLanguage)
                throw new InvalidOperationException($"The drawing core selected an unexpected language: {state}.");
            var history = new FileHistoryItem(new FileHistoryCheckpoint(Guid.NewGuid(), Guid.NewGuid(),
                DateTimeOffset.Now, "drawing.excalidraw", FileCheckpointSource.RestorePost, null, 512, 12, ""));
            result = new
            {
                success = true,
                language = Language,
                canvas = state,
                native = new { export = AppText.Get("Export"), checkpoint = history.Title, restore = history.Badge },
            };
        }
        catch (Exception error) { result = new { success = false, error = error.ToString() }; }
        finally { window.Close(); }
        await File.WriteAllTextAsync(Path.Combine(AppContext.BaseDirectory, $"localization-{Language}.json"), JsonSerializer.Serialize(result));
    }
}
#endif
