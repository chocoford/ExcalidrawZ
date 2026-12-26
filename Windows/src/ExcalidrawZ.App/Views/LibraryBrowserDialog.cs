using ExcalidrawZ.Canvas.Hosting;
using ExcalidrawZ.Domain.Libraries;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;

namespace ExcalidrawZ.App.Views;

public sealed record LibraryBrowserResult(Uri? LibraryUri, bool ImportFromFile);

public static class LibraryBrowserDialog
{
    public static async Task<LibraryBrowserResult> ShowAsync(XamlRoot xamlRoot, ElementTheme theme)
    {
        Uri? selected = null;
        bool fromFile = false;
        bool closed = false;
        WebView2 web = new();
        InfoBar error = new() { Severity = InfoBarSeverity.Error, IsClosable = true };
        ProgressRing progress = new() { Width = 20, Height = 20, IsActive = true };
        Button back = IconButton("\uE72B", "Back");
        Button forward = IconButton("\uE72A", "Forward");
        Button refresh = IconButton("\uE72C", "Refresh");
        Button file = new() { Content = AppText.Get("ImportFromFile_15405f8") };
        Grid header = new() { ColumnSpacing = 8 };
        for (int index = 0; index < 3; index++) header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        FrameworkElement[] controls = [back, forward, refresh, new TextBlock { Text = AppText.Get("LibrariesExcalidrawCom_87562bc"), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis }, progress, file];
        for (int index = 0; index < controls.Length; index++) { Grid.SetColumn(controls[index], index); header.Children.Add(controls[index]); }
        Grid content = new() { RowSpacing = 8, Height = Math.Max(240, Math.Min(560, xamlRoot.Size.Height - 200)) };
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        content.Children.Add(header);
        Grid.SetRow(error, 1); content.Children.Add(error);
        Grid.SetRow(web, 2); content.Children.Add(web);
        ContentDialog dialog = new()
        {
            XamlRoot = xamlRoot, RequestedTheme = theme, Title = AppText.Get("ExcalidrawLibraries_f3b60c0"), Content = content,
            CloseButtonText = AppText.Get("Done_11a6767"), DefaultButton = ContentDialogButton.Close,
        };
        dialog.Closed += (_, _) => closed = true;
        double width = Math.Max(280, Math.Min(960, xamlRoot.Size.Width - 80));
        dialog.Resources["ContentDialogMaxWidth"] = width;
        content.Width = Math.Max(240, width - 48);
        file.Click += (_, _) => { fromFile = true; dialog.Hide(); };
        back.Click += (_, _) => { if (web.CoreWebView2?.CanGoBack == true) web.CoreWebView2.GoBack(); };
        forward.Click += (_, _) => { if (web.CoreWebView2?.CanGoForward == true) web.CoreWebView2.GoForward(); };
        refresh.Click += (_, _) => web.CoreWebView2?.Reload();
        bool SelectLibrary(string navigation)
        {
            if (closed) return false;
            if (LibraryCatalogLink.GetLibraryUri(navigation) is not { } uri) return false;
            selected = uri;
            dialog.Hide();
            return true;
        }
        dialog.Opened += async (_, _) =>
        {
            try
            {
                CoreWebView2 core = await WebViewInitialization.EnsureAsync(web, AppProfile.WebViewDataPath);
                if (closed) return;
                core.Settings.IsWebMessageEnabled = false;
                core.Settings.AreHostObjectsAllowed = false;
                core.PermissionRequested += (_, args) => args.State = CoreWebView2PermissionState.Deny;
                core.NavigationStarting += (_, args) =>
                {
                    if (closed) { args.Cancel = true; return; }
                    if (SelectLibrary(args.Uri) || !Uri.TryCreate(args.Uri, UriKind.Absolute, out Uri? uri) || uri.Scheme != Uri.UriSchemeHttps)
                    { args.Cancel = true; return; }
                    progress.IsActive = true;
                    error.IsOpen = false;
                };
                core.SourceChanged += (_, _) => SelectLibrary(core.Source);
                core.NavigationCompleted += (_, args) =>
                {
                    if (closed) return;
                    progress.IsActive = false;
                    back.IsEnabled = core.CanGoBack;
                    forward.IsEnabled = core.CanGoForward;
                    if (!args.IsSuccess && selected is null)
                    { error.Message = AppText.Get("TheLibraryCatalogCouldNot_ed43eb5"); error.IsOpen = true; }
                };
                core.NewWindowRequested += (_, args) =>
                {
                    args.Handled = true;
                    if (closed) return;
                    if (!SelectLibrary(args.Uri) && Uri.TryCreate(args.Uri, UriKind.Absolute, out Uri? uri) && uri.Scheme == Uri.UriSchemeHttps)
                        web.Source = uri;
                };
                core.DownloadStarting += (_, args) =>
                {
                    args.Cancel = true;
                    if (closed) return;
                    if (Uri.TryCreate(args.DownloadOperation.Uri, UriKind.Absolute, out Uri? uri) && uri.Scheme == Uri.UriSchemeHttps &&
                        uri.AbsolutePath.EndsWith(".excalidrawlib", StringComparison.OrdinalIgnoreCase))
                    { selected = uri; dialog.Hide(); }
                };
                web.Source = new Uri("https://libraries.excalidraw.com");
            }
            catch (Exception exception)
            { if (!closed) { progress.IsActive = false; error.Message = exception.Message; error.IsOpen = true; } }
        };
        try { await dialog.ShowAsync(); }
        finally { closed = true; web.Close(); }
        return new(selected, fromFile);
    }

    private static Button IconButton(string glyph, string label)
    {
        Button button = new() { Content = new FontIcon { Glyph = glyph, FontSize = 14 }, Padding = new Thickness(6), MinWidth = 28 };
        AutomationProperties.SetName(button, label);
        ToolTipService.SetToolTip(button, label);
        return button;
    }
}
