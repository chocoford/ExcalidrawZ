using System.Text.Json;
using ExcalidrawZ.App.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Win32;
using Windows.UI;

namespace ExcalidrawZ.App.ShellPreview;

internal sealed class ExplorerPreviewPane : Grid
{
    private readonly StackPanel feedback = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(16),
        Spacing = 10,
    };
    private readonly ProgressRing progress = new() { Width = 24, Height = 24, IsActive = true };
    private readonly FontIcon icon = new() { FontSize = 22, Visibility = Visibility.Collapsed };
    private readonly TextBlock message = new() { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
    private bool shellDark;

    internal ExplorerPreviewPane(uint? background, uint? foreground)
    {
        IsHitTestVisible = false;
        AutomationProperties.SetName(this, ExplorerPreviewServer.Name);
        AutomationProperties.SetLiveSetting(message, AutomationLiveSetting.Polite);
        message.Text = AppText.Get("Loading_ba3bbbe");
        feedback.Children.Add(progress);
        feedback.Children.Add(icon);
        feedback.Children.Add(message);
        Children.Add(feedback);
        SetShellColors(background, foreground);
    }

    internal void SetShellColors(uint? background, uint? foreground)
    {
        shellDark = background is { } value ? IsDark(FromColorRef(value)) : WindowsUsesDarkTheme();
        RequestedTheme = shellDark ? ElementTheme.Dark : ElementTheme.Light;
        Background = new SolidColorBrush(background is { } fill ? FromColorRef(fill) :
            shellDark ? Color.FromArgb(255, 32, 32, 32) : Color.FromArgb(255, 249, 249, 249));
        var text = new SolidColorBrush(foreground is { } color ? FromColorRef(color) :
            shellDark ? Color.FromArgb(255, 242, 242, 242) : Color.FromArgb(255, 30, 30, 30));
        icon.Foreground = message.Foreground = text;
    }

    internal async Task ShowAsync(ExplorerPreviewContent content, CancellationToken token)
    {
        if (content.State != ExplorerPreviewState.Drawing || content.Document is null)
        {
            switch (content.State)
            {
                case ExplorerPreviewState.Locked: SetFeedback("\uE72E", "LockedDrawing_b31b470"); break;
                case ExplorerPreviewState.Empty: SetFeedback("\uE8A5", "ExplorerPreviewEmptyDrawing"); break;
                case ExplorerPreviewState.TooLarge: SetFeedback("\uE946", "ExplorerPreviewLargeDrawing"); break;
                default: ShowUnavailable(); break;
            }
            return;
        }

        ElementTheme theme = ResolveCanvasTheme();
        var preview = new FileHistoryScenePreview(1000, 1000, theme, explorerPreview: true);
        var canvas = new Viewbox { Child = preview, Stretch = Stretch.Uniform, Margin = new Thickness(12) };
        Children.Insert(0, canvas);
        progress.IsActive = false;
        feedback.Visibility = Visibility.Collapsed;
        try
        {
            await preview.ShowDocumentAsync(content.Document, token);
        }
        catch
        {
            if (!token.IsCancellationRequested) Children.Remove(canvas);
            throw;
        }
    }

    internal void ShowUnavailable() => SetFeedback("\uE946", "PreviewUnavailable_b99fa6c");

    private void SetFeedback(string glyph, string text)
    {
        feedback.Visibility = Visibility.Visible;
        progress.IsActive = false;
        progress.Visibility = Visibility.Collapsed;
        icon.Glyph = glyph;
        icon.Visibility = Visibility.Visible;
        message.Text = AppText.Get(text);
    }

    private ElementTheme ResolveCanvasTheme()
    {
        try
        {
            string path = Path.Combine(AppProfile.DataRoot, "preferences", "settings.json");
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length <= 512 * 1024)
            {
                using var settings = JsonDocument.Parse(stream);
                var root = settings.RootElement;
                if (root.ValueKind == JsonValueKind.Object)
                {
                    foreach (string name in new[] { "CanvasTheme", "AppTheme" })
                    {
                        if (!root.TryGetProperty(name, out var theme) || theme.ValueKind != JsonValueKind.String) continue;
                        if (theme.ValueEquals("light")) return ElementTheme.Light;
                        if (theme.ValueEquals("dark")) return ElementTheme.Dark;
                    }
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
        return shellDark ? ElementTheme.Dark : ElementTheme.Light;
    }

    private static bool WindowsUsesDarkTheme()
    {
        try
        {
            using var theme = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return theme?.GetValue("AppsUseLightTheme") is 0;
        }
        catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException) { return false; }
    }

    private static Color FromColorRef(uint color) => Color.FromArgb(255, (byte)color, (byte)(color >> 8), (byte)(color >> 16));
    private static bool IsDark(Color color) => color.R * 299 + color.G * 587 + color.B * 114 < 128_000;
}
