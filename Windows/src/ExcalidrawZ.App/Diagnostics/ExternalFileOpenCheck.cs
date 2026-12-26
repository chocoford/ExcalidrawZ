#if DEBUG
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json;
using ExcalidrawZ.Canvas.Bridge;
using ExcalidrawZ.Canvas.Hosting;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.App.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.Web.WebView2.Core;
using Microsoft.Windows.AppLifecycle;
using Windows.Graphics;

namespace ExcalidrawZ.App.Diagnostics;

/// <summary>Isolated file activation and real canvas checks. Never constructs MainWindow or accesses the user's library.</summary>
internal static partial class ExternalFileOpenCheck
{
    internal static async Task RunAsync(string role, string directory)
    {
        Window? window = null; WebViewCanvasHost? host = null;
        object report; nint foreground = GetForegroundWindow();
        try
        {
            AppActivationArguments activation = AppInstance.GetCurrent().GetActivatedEventArgs();
            IReadOnlyList<string> paths = NativeDocumentActivation.GetPaths(activation, initialLaunch: true);
            if (paths.Count != 1) throw new InvalidOperationException("The launch did not decode and deduplicate the quoted drawing path.");
            {
                WebView2 view = new();
                TemporaryFilesNavigationItem temporaryHeader = new();
                if (temporaryHeader.Visibility != Visibility.Collapsed) throw new InvalidOperationException("An empty Temporary section is visible.");
                Grid content = new() { Children = { view } };
                NavigationView sidebar = new() { Content = content, IsPaneOpen = true, PaneDisplayMode = NavigationViewPaneDisplayMode.Left, IsSettingsVisible = false };
                sidebar.MenuItems.Add(new NavigationViewItem { Content = "Home" });
                sidebar.MenuItems.Add(new NavigationViewItem { Content = "Collaboration" });
                sidebar.MenuItems.Add(temporaryHeader);
                SidebarNavigationItem myFiles = new() { Content = "My files", SelectsOnInvoked = false, ExpandsOnRowInvoke = true };
                sidebar.MenuItems.Add(myFiles);
                window = new Window { Content = sidebar };
                nint handle = WinRT.Interop.WindowNative.GetWindowHandle(window);
                using NativeParityForegroundGuard foregroundGuard = new(handle);
                nint region = CreateRectRgn(0, 0, 0, 0);
                if (region == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
                if (SetWindowRgn(handle, region, false) == 0)
                { int error = Marshal.GetLastWin32Error(); DeleteObject(region); throw new Win32Exception(error); }
                window.AppWindow.IsShownInSwitchers = false;
                window.AppWindow.MoveAndResize(new RectInt32(-32000, -32000, 800, 600));
                window.AppWindow.Show(false);
                var environment = await CoreWebView2Environment.CreateWithOptionsAsync(null, Path.Combine(directory, "webview-" + role), new CoreWebView2EnvironmentOptions
                { AdditionalBrowserArguments = "--disable-background-timer-throttling --disable-renderer-backgrounding --disable-backgrounding-occluded-windows" });
                await view.EnsureCoreWebView2Async(environment);
                host = new(view);
                int requestedPort = role == "sender" ? int.Parse(File.ReadAllText(Path.Combine(directory, "receiver.ready")), System.Globalization.CultureInfo.InvariantCulture) : 0;
                await host.InitializeAsync(Path.Combine(AppContext.BaseDirectory, "CanvasContent"), requestedPort);
                if (requestedPort != 0 && view.Source.Port == requestedPort) throw new InvalidOperationException("The second window reused the first window's port.");
                ExcalidrawDocument document = ExcalidrawDocument.Parse(await File.ReadAllTextAsync(paths[0]));
                string fileId = Guid.NewGuid().ToString();
                JsonElement loaded = await host.Client.RequestAsync(BridgeMessage.Create(BridgeEvents.OpenDocument,
                    new { document = document.Root, fileName = Path.GetFileName(paths[0]), fileId }), BridgeEvents.DocumentLoaded, TimeSpan.FromSeconds(30));
                if (loaded.GetProperty("elementCount").GetInt32() != 1) throw new InvalidOperationException("The external drawing's element did not load.");
                if (role == "cover")
                {
                    await CheckSlowFileCoverAsync(host, view, content, paths[0], fileId);
                    File.WriteAllText(Path.Combine(directory, "cover.report.json"), JsonSerializer.Serialize(new { success = true }));
                    return;
                }
                JsonElement snapshot = await host.Client.RequestAsync(BridgeMessage.Create(BridgeEvents.RequestExport,
                    new { contextId = fileId, format = "snapshot" }), BridgeEvents.DocumentExport, TimeSpan.FromSeconds(10));
                if (snapshot.GetProperty("document").GetProperty("elements")[0].GetProperty("id").GetString() != document.Root.GetProperty("elements")[0].GetProperty("id").GetString())
                    throw new InvalidOperationException("The canvas snapshot lost the external element.");
                JsonElement liveCover = await host.Client.RequestAsync(BridgeMessage.Create(BridgeEvents.RequestPreview,
                    new { contextId = fileId, theme = "light", maxViewportEdge = 256 }),
                    BridgeEvents.DocumentPreview, TimeSpan.FromSeconds(10));
                if (liveCover.GetProperty("contextId").GetString() != fileId || string.IsNullOrEmpty(liveCover.GetProperty("blobData").GetString()) ||
                    Math.Max(liveCover.GetProperty("width").GetInt32(), liveCover.GetProperty("height").GetInt32()) > 256)
                    throw new InvalidOperationException("The live FileItem cover did not render the current context at thumbnail size.");
                TemporaryDocumentWorkspace workspace = new();
                foreach (string path in paths)
                {
                    workspace.Register(path);
                    temporaryHeader.MenuItems.Add(new NavigationViewItem { Content = Path.GetFileNameWithoutExtension(path), Tag = path });
                }
                temporaryHeader.IsExpanded = false;
                temporaryHeader.RefreshVisibility(reveal: true);
                if (temporaryHeader.Visibility != Visibility.Visible || !temporaryHeader.IsExpanded ||
                    temporaryHeader.Icon is not FontIcon { Glyph: TemporaryFilesNavigationItem.ClockGlyph } ||
                    temporaryHeader.MenuItems.Count != paths.Count)
                    throw new InvalidOperationException("The production Temporary sidebar row did not reveal its drawing with a clock icon.");
                sidebar.UpdateLayout();
                TaskCompletionSource layout = new(TaskCreationOptions.RunContinuationsAsynchronously);
                window.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => layout.TrySetResult());
                await layout.Task.WaitAsync(TimeSpan.FromSeconds(3));
                sidebar.UpdateLayout();
                if (!temporaryHeader.IsLoaded || temporaryHeader.ActualWidth <= 0 || temporaryHeader.ActualHeight <= 0 ||
                    temporaryHeader.MenuItems[0] is not NavigationViewItem { IsLoaded: true, ActualHeight: > 0 })
                    throw new InvalidOperationException("The Temporary section exists in data but is not laid out in the sidebar.");
                await CheckSidebarRevealAsync(window, sidebar, myFiles, temporaryHeader);
                if (role == "receiver")
                {
                    await CheckViewerMirrorAsync(window, sidebar, view, host, fileId, directory);
                    await CheckDeletedCardCoverAsync(host, document, directory);
                    await CheckHistoryThumbnailAsync(host, document);
                    await CheckAnnotationAndImageImportsAsync(directory);
                    File.WriteAllText(Path.Combine(directory, "receiver.ready"), view.Source.Port.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(30);
                    while (!File.Exists(Path.Combine(directory, "sender.report.json")))
                    {
                        if (DateTimeOffset.UtcNow > deadline) throw new TimeoutException("The second window did not finish its check.");
                        await Task.Delay(100);
                    }
                    // The first window must still expose its own drawing after the second has loaded another.
                    snapshot = await host.Client.RequestAsync(BridgeMessage.Create(BridgeEvents.RequestExport,
                        new { contextId = fileId, format = "snapshot" }), BridgeEvents.DocumentExport, TimeSpan.FromSeconds(10));
                    if (snapshot.GetProperty("document").GetProperty("elements")[0].GetProperty("id").GetString() != document.Root.GetProperty("elements")[0].GetProperty("id").GetString())
                        throw new InvalidOperationException("Opening the second window replaced the first window's scene.");
                }
                temporaryHeader.MenuItems.Clear(); temporaryHeader.RefreshVisibility();
                if (temporaryHeader.Visibility != Visibility.Collapsed) throw new InvalidOperationException("Closing the last temporary item left its section visible.");
                if (foregroundGuard.TookFocus || GetForegroundWindow() == handle)
                    throw new InvalidOperationException("The invisible sidebar check took foreground focus.");
                report = new { success = true, paths = paths.Count, independentWindow = true, temporaryDocuments = workspace.Paths.Count,
                    temporarySidebarVisible = true, temporaryClockIcon = true, reopenedGroupExpanded = true, emptySectionCollapsed = true,
                    linkedFileSelected = true, ancestorFoldersExpanded = true, folderOnlySelection = true, revealDoesNotInvoke = true,
                    firstChildFolderRevealed = true, rowActivationPreservesExpansion = true, chevronExpansionDoesNotNavigate = true, sectionRowTogglesExpansion = true,
                    viewerMirrorVerified = role == "receiver", deletedCardCoverVerified = role == "receiver",
                    historyThumbnailVerified = role == "receiver",
                    annotationInsertionAndImageImportsVerified = role == "receiver",
                    loadedElements = loaded.GetProperty("elementCount").GetInt32(), occupiedPortFallback = true, foregroundUnchanged = GetForegroundWindow() == foreground };
            }
        }
        catch (Exception exception) { report = new { success = false, error = exception.ToString() }; }
        finally
        {
            host?.Dispose(); window?.Close();
        }
        File.WriteAllText(Path.Combine(directory, role + ".report.json"), JsonSerializer.Serialize(report));
    }

    private static async Task CheckSidebarRevealAsync(Window window, NavigationView sidebar,
        NavigationViewItem myFiles, TemporaryFilesNavigationItem temporaryHeader)
    {
        int invoked = 0;
        sidebar.ItemInvoked += (_, _) => invoked++;
        SidebarNavigationItem linked = new() { Content = "Linked Storage", SelectsOnInvoked = false, ExpandsOnRowInvoke = true };
        sidebar.MenuItems.Add(linked);
        foreach (NavigationViewItem section in new[] { myFiles, linked })
        {
            SidebarNavigationItem root = new() { Content = "Root" }, nested = new() { Content = "Nested" };
            NavigationViewItem
                unrelated = new() { Content = "Other folder" }, document = new() { Content = "Drawing" };
            section.MenuItems.Add(root); root.MenuItems.Add(nested); root.MenuItems.Add(unrelated);
            nested.MenuItems.Add(document);
            section.IsExpanded = root.IsExpanded = nested.IsExpanded = false;
            if (!SidebarNavigation.Reveal(sidebar, document) || !ReferenceEquals(sidebar.SelectedItem, document) ||
                !section.IsExpanded || !root.IsExpanded || !nested.IsExpanded || unrelated.IsExpanded)
                throw new InvalidOperationException("Opening a drawing did not reveal and select its own sidebar branch.");
            sidebar.UpdateLayout();
            TaskCompletionSource layout = new(TaskCreationOptions.RunContinuationsAsynchronously);
            window.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => layout.TrySetResult());
            await layout.Task.WaitAsync(TimeSpan.FromSeconds(3));
            sidebar.UpdateLayout();
            DateTimeOffset layoutDeadline = DateTimeOffset.UtcNow.AddSeconds(3);
            while (!document.IsLoaded && DateTimeOffset.UtcNow < layoutDeadline)
            { await Task.Delay(20); sidebar.UpdateLayout(); }
            if (!document.IsLoaded || document.ActualHeight <= 0 || !document.IsSelected)
                throw new InvalidOperationException($"The active drawing row was not laid out and selected in {section.Content}: loaded={document.IsLoaded}, height={document.ActualHeight}, selected={document.IsSelected}, current={ReferenceEquals(sidebar.SelectedItem, document)}.");
            CheckSectionRowActivation(sidebar, (SidebarNavigationItem)section);
            // Reopening the cached drawing must reveal the branch again without invoking it.
            root.IsExpanded = false;
            if (!SidebarNavigation.Reveal(sidebar, document) || !root.IsExpanded)
                throw new InvalidOperationException("Reopening the current drawing left its folder collapsed.");
            CheckRowActivation(sidebar, root);
            nested.MenuItems.Remove(document);
            if (!SidebarNavigation.Reveal(sidebar, nested) || !ReferenceEquals(sidebar.SelectedItem, nested))
                throw new InvalidOperationException("The folders-only sidebar did not select the containing folder.");

            SidebarNavigationItem emptyFolder = new() { Content = "Previously empty" };
            section.MenuItems.Add(emptyFolder);
            sidebar.SelectedItem = emptyFolder;
            SidebarNavigationItem created = new() { Content = "New group" };
            TaskCompletionSource bringIntoView = new(TaskCreationOptions.RunContinuationsAsynchronously);
            created.BringIntoViewRequested += (_, _) => bringIntoView.TrySetResult();
            emptyFolder.MenuItems.Add(created);
            emptyFolder.IsExpanded = false;
            if (!SidebarNavigation.Reveal(sidebar, created, focus: true) || !emptyFolder.IsExpanded)
                throw new InvalidOperationException("Creating the first child did not expand its parent.");
            await bringIntoView.Task.WaitAsync(TimeSpan.FromSeconds(3));
            if (!created.IsLoaded || !created.IsSelected || !ReferenceEquals(sidebar.SelectedItem, created))
                throw new InvalidOperationException("The new folder was not selected and brought into view.");
            section.IsExpanded = false;
        }
        temporaryHeader.IsExpanded = false;
        if (!SidebarNavigation.Reveal(sidebar, (NavigationViewItem)temporaryHeader.MenuItems[0]) || !temporaryHeader.IsExpanded)
            throw new InvalidOperationException("Opening a temporary drawing did not reveal its section.");
        object? selected = sidebar.SelectedItem;
        if (SidebarNavigation.Reveal(sidebar, new NavigationViewItem()) || !ReferenceEquals(selected, sidebar.SelectedItem))
            throw new InvalidOperationException("A detached file changed the sidebar selection.");
        if (invoked != 0) throw new InvalidOperationException("Revealing the file invoked navigation and could reload the canvas.");
    }

    private static void CheckRowActivation(NavigationView sidebar, SidebarNavigationItem row)
    {
        if (!row.HasRowInputSurface) throw new InvalidOperationException("The native sidebar template has no row input surface.");
        int activations = 0;
        row.RowInvoked += (_, _) => activations++;
        AutomationPeer peer = FrameworkElementAutomationPeer.CreatePeerForElement(row);
        IInvokeProvider invoke = (IInvokeProvider)peer.GetPattern(PatternInterface.Invoke);
        IExpandCollapseProvider chevron = (IExpandCollapseProvider)peer.GetPattern(PatternInterface.ExpandCollapse);
        chevron.Collapse();
        if (activations != 0 || row.IsExpanded) throw new InvalidOperationException("Collapsing a sidebar folder activated its content.");
        invoke.Invoke();
        if (activations != 1 || row.IsExpanded || !ReferenceEquals(sidebar.SelectedItem, row))
            throw new InvalidOperationException("Activating a collapsed sidebar row expanded it or failed to select it.");
        chevron.Expand();
        if (activations != 1 || !row.IsExpanded) throw new InvalidOperationException("Expanding a sidebar folder activated its content.");
        invoke.Invoke();
        if (activations != 2 || !row.IsExpanded) throw new InvalidOperationException("Activating an expanded sidebar row collapsed it.");
        row.IsEnabled = false;
        invoke.Invoke();
        row.IsEnabled = true;
        if (activations != 2) throw new InvalidOperationException("A disabled sidebar row was activated.");
    }

    private static void CheckSectionRowActivation(NavigationView sidebar, SidebarNavigationItem section)
    {
        int navigations = 0;
        EventHandler onInvoked = (_, _) => navigations++;
        section.RowInvoked += onInvoked;
        try
        {
            object? selected = sidebar.SelectedItem;
            AutomationPeer peer = FrameworkElementAutomationPeer.CreatePeerForElement(section);
            IInvokeProvider row = (IInvokeProvider)peer.GetPattern(PatternInterface.Invoke);
            IExpandCollapseProvider chevron = (IExpandCollapseProvider)peer.GetPattern(PatternInterface.ExpandCollapse);
            chevron.Collapse(); row.Invoke();
            if (!section.IsExpanded || navigations != 0 || !ReferenceEquals(sidebar.SelectedItem, selected))
                throw new InvalidOperationException("A section row must expand without navigating or changing the selected file.");
            row.Invoke();
            if (section.IsExpanded || navigations != 0 || !ReferenceEquals(sidebar.SelectedItem, selected))
                throw new InvalidOperationException("A section row must collapse without navigating or changing the selected file.");
            row.Invoke(); chevron.Collapse();
            if (section.IsExpanded || navigations != 0)
                throw new InvalidOperationException("The section chevron must toggle only once without navigating.");
            section.IsEnabled = false; row.Invoke(); section.IsEnabled = true;
            if (section.IsExpanded || navigations != 0) throw new InvalidOperationException("A disabled section row must not expand.");
            chevron.Expand();
        }
        finally { section.RowInvoked -= onInvoked; section.IsEnabled = true; }
    }

    [DllImport("user32.dll", ExactSpelling = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern nint GetForegroundWindow();
    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern nint CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll", ExactSpelling = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteObject(nint value);
    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern int SetWindowRgn(nint window, nint region, [MarshalAs(UnmanagedType.Bool)] bool redraw);
}
#endif
