#if DEBUG
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json;
using ExcalidrawZ.App.Views;
using ExcalidrawZ.App.ViewModels;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Storage.Cloud;
using ExcalidrawZ.Storage.Documents;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.Graphics;

namespace ExcalidrawZ.App.Diagnostics;

internal static partial class NativeParityCheck
{
    internal static async Task RunAsync()
    {
        void Stage(string value) => File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "parity-native-stage.txt"), value);
        Stage("starting");
        Window? window = null; nint foreground = GetForegroundWindow(); object report;
        try
        {
            window = new(); nint handle = WinRT.Interop.WindowNative.GetWindowHandle(window);
            using NativeParityForegroundGuard foregroundGuard = new(handle);
            // UI automation can request keyboard focus. A disabled native host
            // cannot activate, while its synthetic XAML tree remains renderable.
            _ = EnableWindow(handle, false);
            Stage("created window");
            nint region = CreateRectRgn(0, 0, 0, 0); if (region == 0 || SetWindowRgn(handle, region, false) == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            window.AppWindow.IsShownInSwitchers = false; window.AppWindow.MoveAndResize(new RectInt32(-32000, -32000, 1000, 800));
            Grid root = new() { Width = 800, Height = 720 }; window.Content = root; window.AppWindow.Show(false);
            using (LockedContentActivityMonitor monitor = new(handle, window.DispatcherQueue))
            {
                List<bool> events = []; monitor.SessionChanged += events.Add;
                _ = SendMessage(handle, 0x02B1, 7, 0); _ = SendMessage(handle, 0x02B1, 8, 0);
                Check(events.Count == 2 && events[0] && !events[1], "Session-lock notifications did not traverse the production hook.");
            }
            Stage("session notifications verified");
            Stage("MCP PDF export");
            using (CancellationTokenSource exportTimeout = new(TimeSpan.FromSeconds(20)))
            {
                byte[] pdf = await MainWindow.CreateMcpPdfAsync("MCP test",
                    """<svg xmlns="http://www.w3.org/2000/svg" width="120" height="100" viewBox="0 0 120 100"><rect x="10" y="10" width="90" height="80" fill="blue"/></svg>""",
                    exportTimeout.Token);
                Check(pdf.AsSpan().StartsWith("%PDF-"u8), "MCP export did not produce a PDF.");
            }
            List<object> layouts = [];
            foreach (ElementTheme theme in new[] { ElementTheme.Light, ElementTheme.Dark })
            {
                root.RequestedTheme = theme;
                Stage($"{theme}: sidebar drawing icon");
                await CheckSidebarDrawingIconAsync(root);
                Stage($"{theme}: file history detail");
                await CheckFileHistoryDetailAsync(root);
                foreach (double width in new[] { 800d, 360d })
                {
                    root.Width = width;
                    Stage($"{theme} {width}: all Settings pages");
                    await CheckAllSettingsAsync(root);
                    Stage($"{theme} {width}: Settings navigation selection");
                    await CheckSidebarSettingsSelectionAsync(root);
                    Stage($"{theme} {width}: AI settings");
                    await CheckAiSettingsAsync(root);
                    Stage($"{theme} {width}: Trash");
                    LibraryTrashView trash = new(); root.Children.Clear(); root.Children.Add(trash);
                    Guid first = Guid.NewGuid(), second = Guid.NewGuid();
                    trash.SetItems([new(first, "A long drawing name 文件", LibraryItemKind.File, DateTimeOffset.UtcNow, "C:\\Synthetic\\Drawing.excalidraw"),
                        new(second, "Folder", LibraryItemKind.Group, DateTimeOffset.UtcNow, "C:\\Synthetic\\Folder")]);
                    await Layout(root);
                    DateTimeOffset loadedDeadline = DateTimeOffset.UtcNow.AddSeconds(2);
                    while (!trash.IsLoaded && DateTimeOffset.UtcNow < loadedDeadline) { await Task.Delay(20); await Layout(root); }
                    Check(trash.IsLoaded, "Recently Deleted did not attach to the native visual tree.");
                    CheckButtonsInside(root, "Recently Deleted");
                    var grid = Descendants<GridView>(trash).Single();
                    Check(!Descendants<ListView>(trash).Any() && grid.SelectionMode == ListViewSelectionMode.Extended, "Recently Deleted must reuse the native file card grid with multi-selection.");
                    var homeCards = Descendants<FileHomeItemView>(grid).ToArray();
                    Check(homeCards.Length == 2 && homeCards.All(card => !card.IsInteractive), $"Deleted cards must reuse the file home presentation and let the grid own selection: cards={homeCards.Length}, interactive={string.Join(',', homeCards.Select(card => card.IsInteractive))}, items={grid.Items.Count}, loaded={grid.IsLoaded}, size={grid.ActualWidth}x{grid.ActualHeight}.");
                    Check(homeCards.All(card => Descendants<Button>(card).All(button => !button.IsHitTestVisible && !button.IsTabStop)), "Deleted cards must not intercept native grid selection.");
                    Check(homeCards.All(card => Descendants<TextBlock>(card).Any(text => text.Text == card.Document!.DisplayName)), "Deleted-card names did not bind to the shared file presentation.");
                    var retainedCover = new BitmapImage(); var cardDocument = homeCards[0].Document!;
                    cardDocument.TrySetCover(retainedCover, "light", cardDocument.CoverRevision);
                    cardDocument.UpdateLibraryLocation(cardDocument.Path, "Updated card name", null);
                    await Layout(root);
                    Check(Descendants<Image>(homeCards[0]).Any(image => ReferenceEquals(image.Source, retainedCover)) &&
                        Descendants<TextBlock>(homeCards[0]).Any(text => text.Text == "Updated card name"), "Shared cards did not apply lazy cover or metadata updates.");
                    long oldCoverRevision = cardDocument.CoverRevision;
                    cardDocument.SetCoverAccess(FileCoverAccess.Locked);
                    await Layout(root);
                    bool ShowsIcon(FileHomeItemView card, string name) => Descendants<FontIcon>(card).Any(icon =>
                        AutomationProperties.GetName(icon) == name && icon.Visibility == Visibility.Visible);
                    Check(ShowsIcon(homeCards[0], "Locked drawing") && !ShowsIcon(homeCards[1], "Locked drawing"),
                        "Only the locked cover should display the lock icon.");
                    Check(!Descendants<Image>(homeCards[0]).Any(image => image.Source is not null) &&
                        !cardDocument.TrySetCover(retainedCover, "light", oldCoverRevision), "Locking must clear the old image and reject a late preview.");
                    if (theme == ElementTheme.Dark && width == 800)
                        await RenderSettingsPageAsync(root, "File-card-locked-dark.png");
                    cardDocument.SetCoverAccess(FileCoverAccess.TemporarilyUnlocked);
                    Check(cardDocument.TrySetCover(retainedCover, "light", cardDocument.CoverRevision), "Unlocking should permit a new cover.");
                    await Layout(root);
                    Check(!ShowsIcon(homeCards[0], "Locked drawing") && ShowsIcon(homeCards[0], "Temporarily unlocked") &&
                        Descendants<Image>(homeCards[0]).Any(image => ReferenceEquals(image.Source, retainedCover)),
                        "The temporarily unlocked card should display its cover and a key icon.");
                    IReadOnlyList<Guid>? recovered = null, deleted = null;
                    trash.RecoverRequested += ids => recovered = ids; trash.DeleteRequested += ids => deleted = ids;
                    grid.SelectAll();
                    var menu = (MenuFlyout)grid.ContextFlyout;
                    var recover = menu.Items.OfType<MenuFlyoutItem>().First(); var remove = menu.Items.OfType<MenuFlyoutItem>().Last();
                    Check(recover.Text == "Recover 2 items" && remove.Text == "Delete 2 items permanently", "Deleted-item actions do not reflect the selection.");
                    Invoke(recover); Invoke(remove);
                    Check(recovered is { Count: 2 } && recovered.Contains(first) && recovered.Contains(second) && deleted is { Count: 2 }, "Batch recover/delete did not retain the selected identities.");
                    trash.SetItems([new(second, "Folder", LibraryItemKind.Group, DateTimeOffset.UtcNow, "C:\\Synthetic\\Folder")]);
                    Check(grid.SelectedItems.Count == 1 && ((LibraryTrashCard)grid.SelectedItems[0]).Item.Id == second, "Refreshing deleted items lost the surviving selection.");
                    trash.SetItems([new(first, "Deleting", LibraryItemKind.File, DateTimeOffset.UtcNow, "C:\\Synthetic\\Deleting.excalidraw", IsPurging: true)],
                        item => SidebarDocumentItem.FromPath(item.OriginalPath, modifiedAt: item.DeletedAt.UtcDateTime));
                    grid.SelectAll();
                    Check(!recover.IsEnabled && remove.IsEnabled && !trash.CoverDocuments.Any(),
                        "An interrupted permanent deletion must be retryable without allowing recovery or preview.");
                    Stage($"{theme} {width}: cloud conflict");
                    CloudConflictResolutionView conflict = new("Synthetic drawing") { MaxHeight = 680 }; root.Children.Clear(); root.Children.Add(conflict);
                    conflict.SetSnapshot(new(new(Guid.NewGuid(), "A.excalidraw", DateTimeOffset.UtcNow), "{}"u8.ToArray(), "{}"u8.ToArray(), null, "local", "remote"), null, null);
                    await Layout(root); CheckButtonsInside(root, "Cloud conflict");
                    Stage($"{theme} {width}: Viewer controls");
                    CanvasViewerControls viewer = new() { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top }; root.Children.Clear(); root.Children.Add(viewer); await Layout(root);
                    var expand = Descendants<Button>(viewer).Single(button => AutomationProperties.GetName(button) == AppText.Get("ViewerExpand")); Invoke(expand); await Layout(root);
                    var picks = Descendants<Button>(viewer).Where(button => AutomationProperties.GetName(button).StartsWith(AppText.Format("ViewerSwatch", "#"), StringComparison.Ordinal)).ToArray();
                    Check(picks.Length == 5, "Viewer quick color palette is missing."); Invoke(picks[3]); Check(viewer.PointerColor == "#a8e2ff", "Viewer quick color does not change the option."); CheckButtonsInside(root, "Viewer");
                    ScreenAnnotationRegionView area = new(); root.Children.Clear(); root.Children.Add(area); await Layout(root); area.SetSelection(new(20, 30, 200, 140)); await Layout(root);
                    Stage($"{theme} {width}: capture region");
                    Check(area.Children.OfType<Thumb>().Count() == 12, "Capture region must expose four move borders and eight resize handles.");
                    Check(area.Children.OfType<Thumb>().All(thumb => thumb.ActualWidth > 0 && thumb.ActualHeight > 0), "Capture region has a collapsed hit target.");
                    layouts.Add(new { width, theme = theme.ToString(), settingsCategories = 9, fontSelection = true, aiSettings = true, trash = true, conflicts = true, viewerColors = picks.Length, regionHandles = 8 });
                }
            }
            Check(!foregroundGuard.TookFocus && handle != GetForegroundWindow(), "The native diagnostic took foreground focus.");
            report = new { success = true, sessionNotifications = true, layouts, diagnosticNeverFocused = true, foregroundUnchanged = foreground == GetForegroundWindow() };
        }
        catch (Exception error) { report = new { success = false, error = error.ToString(), foregroundUnchanged = foreground == GetForegroundWindow() }; }
        finally { window?.Close(); }
        await File.WriteAllTextAsync(Path.Combine(AppContext.BaseDirectory, "parity-native-check.json"), JsonSerializer.Serialize(report));
    }
    private static async Task CheckSidebarDrawingIconAsync(Grid root)
    {
        var document = SidebarDocumentItem.FromPath(@"C:\Synthetic\Protected.excalidraw");
        var icon = SidebarDrawingIcon.Create(document);
        Grid row = new()
        {
            Width = 112,
            Height = 40,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Black),
            ColumnSpacing = 6,
            ColumnDefinitions = { new() { Width = GridLength.Auto }, new() },
        };
        TextBlock label = new()
        {
            Text = "Untitled",
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
        };
        Grid.SetColumn(label, 1);
        row.Children.Add(icon);
        row.Children.Add(label);
        root.Children.Clear();
        root.Children.Add(row);
        var drawing = Descendants<Microsoft.UI.Xaml.Shapes.Path>(icon).Single();
        drawing.Fill = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 240, 20, 180));
        await Layout(root);
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(row);
        var buffer = await bitmap.GetPixelsAsync();
        byte[] pixels = new byte[buffer.Length];
        using (var reader = Windows.Storage.Streams.DataReader.FromBuffer(buffer)) reader.ReadBytes(pixels);
        int[] visibleRows = Enumerable.Range(0, pixels.Length / 4)
            .Where(index => pixels[index * 4] > 100 && pixels[index * 4 + 1] < 70 && pixels[index * 4 + 2] > 140)
            .Select(index => index / bitmap.PixelWidth).ToArray();
        int[] textRows = Enumerable.Range(0, pixels.Length / 4)
            .Where(index => pixels[index * 4] > 160 && pixels[index * 4 + 1] > 160 && pixels[index * 4 + 2] > 160)
            .Select(index => index / bitmap.PixelWidth).ToArray();
        Check(visibleRows.Length > 0 && textRows.Length > 0, "The sidebar drawing icon and label must both render.");
        double dipPerPixel = row.ActualHeight / bitmap.PixelHeight;
        double visibleHeight = (visibleRows.Max() - visibleRows.Min() + 1) * dipPerPixel;
        double iconCenter = (visibleRows.Max() + visibleRows.Min() + 1) * dipPerPixel / 2;
        double textCenter = (textRows.Max() + textRows.Min() + 1) * dipPerPixel / 2;
        Check(visibleHeight >= 12 && visibleHeight <= 15 && Math.Abs(iconCenter - textCenter) <= 2,
            $"The Excalidraw sidebar icon rendered {visibleHeight:F1} DIPs tall and was offset from the label by {iconCenter - textCenter:F1} DIPs.");

        Border Badge(string name)
        {
            var glyph = Descendants<FontIcon>(icon).Single(element => AutomationProperties.GetName(element) == name);
            return (Border)VisualTreeHelper.GetParent(glyph);
        }
        var locked = Badge("Locked drawing");
        var unlocked = Badge("Temporarily unlocked");
        Check(locked.Visibility == Visibility.Collapsed && unlocked.Visibility == Visibility.Collapsed,
            "An unprotected sidebar row displayed a lock badge.");
        document.SetCoverAccess(FileCoverAccess.Locked);
        await Layout(root);
        Check(locked.Visibility == Visibility.Visible && unlocked.Visibility == Visibility.Collapsed,
            "The sidebar row did not display its locked badge.");
        document.SetCoverAccess(FileCoverAccess.TemporarilyUnlocked);
        await Layout(root);
        Check(locked.Visibility == Visibility.Collapsed && unlocked.Visibility == Visibility.Visible,
            "Unlocking did not switch the sidebar badge to a key.");
        document.SetCoverAccess(FileCoverAccess.Locked);
        await Layout(root);
        Check(locked.Visibility == Visibility.Visible && unlocked.Visibility == Visibility.Collapsed,
            "Relocking did not restore the sidebar lock badge.");
    }

    private static void Check(bool condition, string error) { if (!condition) throw new InvalidOperationException(error); }
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i); if (child is T match) yield return match;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }
    private static void CheckButtonsInside(FrameworkElement root, string component)
    {
        foreach (var button in Descendants<ButtonBase>(root).Where(button => button.Visibility == Visibility.Visible && button.ActualWidth > 0))
        {
            Rect bounds = button.TransformToVisual(root).TransformBounds(new Rect(0, 0, button.ActualWidth, button.ActualHeight));
            Check(bounds.Left >= -1 && bounds.Right <= root.ActualWidth + 1, $"{component} clips a command at width {root.ActualWidth}: {bounds}.");
        }
    }
    private static void Invoke(FrameworkElement element)
    {
        var peer = FrameworkElementAutomationPeer.CreatePeerForElement(element);
        if (peer.GetPattern(PatternInterface.Invoke) is IInvokeProvider invoke) invoke.Invoke();
        else if (peer.GetPattern(PatternInterface.Toggle) is IToggleProvider toggle) toggle.Toggle();
        else throw new InvalidOperationException($"{element.GetType().Name} has no invoke/toggle automation pattern.");
    }
    private static async Task Layout(FrameworkElement root)
    {
        for (int pass = 0; pass < 3; pass++)
        {
            root.Measure(new Size(root.Width, root.Height)); root.Arrange(new Rect(0, 0, root.Width, root.Height)); root.UpdateLayout();
            TaskCompletionSource tick = new(TaskCreationOptions.RunContinuationsAsynchronously); root.DispatcherQueue.TryEnqueue(() => tick.TrySetResult()); await tick.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool EnableWindow(nint window, [MarshalAs(UnmanagedType.Bool)] bool enable);
    [DllImport("user32.dll")] private static extern nint SendMessage(nint hwnd, uint message, nuint wParam, nint lParam);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern nint CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("user32.dll", SetLastError = true)] private static extern int SetWindowRgn(nint window, nint region, [MarshalAs(UnmanagedType.Bool)] bool redraw);
}
#endif
