using System.Text.Json.Nodes;
using ExcalidrawZ.Domain.Documents;
using ExcalidrawZ.Storage.Documents;
using ExcalidrawZ.Storage.Mcp;
using ExcalidrawZ.Storage.AI;
using ExcalidrawZ.App.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private LoopbackMcpServer? mcpServer;
    private McpBasicRuntime? mcpRuntime;
    private readonly SemaphoreSlim mcpGate = new(1, 1);
    private int runningMcpPort;
    private string? mcpError;
    private McpSettingsView? mcpSettingsView;
    private readonly List<AuxiliaryCanvasWindow> mcpWindows = [];

    private static string DefaultMcpReadMe => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Assets", "MCP", "basic-readme.txt"));

    private async Task UpdateMcpAsync()
    {
        await mcpGate.WaitAsync();
        try
        {
            bool enabled = !isDisposed && preferencesService.Preferences.McpEnabled;
            if (mcpServer is not null && (!enabled || runningMcpPort != preferencesService.Preferences.McpPort))
            { await mcpServer.DisposeAsync(); mcpServer = null; mcpRuntime = null; }
            if (enabled && mcpServer is null)
            {
                var runtime = new McpBasicRuntime(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ExcalidrawZ", "mcp", "checkpoints"),
                    new AtomicFileDocumentStore(), (elements, camera, token) => OnUiAsync(() => PublishMcpDiagramAsync(elements, camera, token), token));
                runtime.ReadLiveCheckpoint = (id, token) => OnUiAsync(async () =>
                {
                    var window = mcpWindows.LastOrDefault(window => !window.IsClosed && window.CheckpointId == id);
                    return window is null ? null : await window.SnapshotAsync(token);
                }, token);
                runtime.ReadMe = preferencesService.Preferences.McpReadMe ?? DefaultMcpReadMe;
                runtime.OptimizedTools = CreateOptimizedMcpCatalog();
                runtime.OptimizedEnabled = () => preferencesService.Preferences.McpOptimized && subscriptionEntitlements.CanUseOptimizedMcpServices && runtime.OptimizedTools.Count > 0;
                if (runtime.OptimizedTools.Count > 0) runtime.OptimizedInstructions = File.ReadAllText(Path.Combine(PrivateServiceConfiguration.ToolContractsDirectory, AiToolContracts.McpInstructions));
                runtime.CallOptimized = (name, arguments, token) => OnUiAsync(() => ExecuteOptimizedMcpAsync(name, arguments, token), token);
                var server = new LoopbackMcpServer(runtime.HandleAsync);
                try { server.Start(preferencesService.Preferences.McpPort); }
                catch { await server.DisposeAsync(); throw; }
                mcpServer = server; mcpRuntime = runtime; runningMcpPort = server.Port;
            }
            if (mcpRuntime is not null) mcpRuntime.ReadMe = preferencesService.Preferences.McpReadMe ?? DefaultMcpReadMe;
            mcpError = null;
        }
        catch (Exception exception) { mcpError = exception.Message; }
        finally
        {
            mcpSettingsView?.SetStatus(mcpServer is not null, mcpError);
            mcpGate.Release();
        }
    }

    private async Task<T> OnUiAsync<T>(Func<Task<T>> action, CancellationToken token)
    {
        if (DispatcherQueue.HasThreadAccess) { token.ThrowIfCancellationRequested(); return await action(); }
        TaskCompletionSource<T> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!DispatcherQueue.TryEnqueue(async () =>
        {
            try { token.ThrowIfCancellationRequested(); if (isDisposed) throw new OperationCanceledException("The app is closed."); completion.TrySetResult(await action()); }
            catch (OperationCanceledException) { completion.TrySetCanceled(token); }
            catch (Exception exception) { completion.TrySetException(exception); }
        })) throw new OperationCanceledException("The app is closed.");
        return await completion.Task.WaitAsync(token);
    }

    private async Task<McpPublishedDiagram> PublishMcpDiagramAsync(JsonArray skeleton, JsonObject? camera, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        AuxiliaryCanvasWindow window = new("MCP diagram", async document =>
        {
            var created = await defaultLibraryDocuments.CreateFromDocumentAsync(document, defaultGroupPath);
            LoadDefaultLibraryDocuments(); ViewModel.StatusText = "Saved " + created.DisplayName + " to My Files";
        });
        string id = Guid.NewGuid().ToString("N"); window.CheckpointId = id; mcpWindows.Add(window);
        window.Closed += (_, _) => mcpWindows.Remove(window); window.Activate();
        try
        {
            await window.InitializeAsync(token);
            JsonArray elements = await window.ConvertElementsAsync(skeleton, token);
            JsonObject scene = JsonNode.Parse(ExcalidrawDocument.CreateEmpty().ToJson())!.AsObject(); scene["elements"] = elements;
            if (camera is not null)
            {
                var state = scene["appState"]!.AsObject();
                double x = camera["x"]?.GetValue<double>() ?? 0, y = camera["y"]?.GetValue<double>() ?? 0;
                double width = camera["width"]?.GetValue<double>() ?? 960;
                if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(width) || width <= 0) throw new ArgumentException("Invalid camera bounds.");
                state["scrollX"] = -x; state["scrollY"] = -y; state["zoom"] = new JsonObject { ["value"] = Math.Clamp(900 / width, 0.1, 30) };
            }
            await window.LoadAsync(scene, token); return new(id, await window.SnapshotAsync(token));
        }
        catch { window.Close(); throw; }
    }

    private McpSettingsView CreateMcpSettings()
    {
        var prefs = preferencesService.Preferences;
        McpSettingsView panel = new(prefs.McpEnabled, prefs.McpOptimized && subscriptionEntitlements.CanUseOptimizedMcpServices, prefs.McpPort);
        mcpSettingsView = panel; panel.SetStatus(mcpServer is not null, mcpError);
        panel.EnabledChanged += async enabled => await RunMenuActionAsync("MCP Server", async () =>
        {
            prefs.McpEnabled = enabled; await preferencesService.SaveAsync(); await UpdateMcpAsync();
        });
        panel.PortChanged += async port => await RunMenuActionAsync("MCP port", async () =>
        {
            prefs.McpPort = port; await preferencesService.SaveAsync(); await UpdateMcpAsync();
        });
        panel.ModeChanged += async optimized => await RunMenuActionAsync("MCP interaction mode", async () =>
        {
            if (optimized && !subscriptionEntitlements.CanUseOptimizedMcpServices)
            { panel.SetOptimized(false); await ShowSubscriptionUpgradeAsync(SubscriptionUpgradeReason.Mcp); return; }
            prefs.McpOptimized = optimized; await preferencesService.SaveAsync();
        });
        panel.EditGuideRequested += async () => await RunMenuActionAsync("Basic MCP ReadMe", EditMcpReadMeAsync);
        panel.ConnectRequested += async () => await ShowMcpSettingsSheetAsync("Connect MCP Client", new McpConnectionGuideView(prefs.McpPort, prefs.McpEnabled));
        panel.ModeHelpRequested += async () =>
        {
            StackPanel help = new() { Spacing = 16 };
            help.Children.Add(SettingsFormLayout.Row("Basic", "Matches the excalidraw-mcp tool set: read the guide, create a view, and exchange MCP checkpoints."));
            help.Children.Add(SettingsFormLayout.Row("Optimized", "Designed for full ExcalidrawZ workflows, from editing existing files to checking, exporting, and reusing app content."));
            await ShowMcpSettingsSheetAsync("Interaction Mode", help);
        };
        return panel;
    }

    private async Task EditMcpReadMeAsync()
    {
        TextBox draft = new() { Text = preferencesService.Preferences.McpReadMe ?? DefaultMcpReadMe, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 360, MaxLength = 256 * 1024, FontFamily = new("Cascadia Mono") };
        Button reset = new() { Content = "Restore Default", HorizontalAlignment = HorizontalAlignment.Right };
        reset.IsEnabled = draft.Text != DefaultMcpReadMe;
        reset.Click += (_, _) => draft.Text = DefaultMcpReadMe;
        draft.TextChanged += (_, _) => reset.IsEnabled = draft.Text != DefaultMcpReadMe;
        if (await ShowMcpSettingsSheetAsync("Basic MCP ReadMe", draft, draft, reset))
        {
            preferencesService.Preferences.McpReadMe = draft.Text == DefaultMcpReadMe ? null : draft.Text;
            await preferencesService.SaveAsync(); await UpdateMcpAsync();
        }
    }

    private async Task<bool> ShowMcpSettingsSheetAsync(string title, FrameworkElement content, TextBox? draft = null, Button? restore = null)
    {
        ContentDialog dialog = new() { XamlRoot = RootGrid.XamlRoot, RequestedTheme = RootGrid.ActualTheme };
        dialog.Resources["ContentDialogMaxWidth"] = 648d;
        StackPanel body = new() { Spacing = 16 };
        Grid header = new() { ColumnSpacing = 12, RowSpacing = 8, ColumnDefinitions = { new() { Width = new(1, GridUnitType.Star) }, new() { Width = GridLength.Auto }, new() { Width = GridLength.Auto } }, RowDefinitions = { new() { Height = GridLength.Auto }, new() { Height = GridLength.Auto } } };
        header.Children.Add(new TextBlock { Text = title, FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
        Button close = new() { Content = new FontIcon { Glyph = "\uE711", FontSize = 12 }, Style = (Style)Application.Current.Resources["SubtleButtonStyle"] };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(close, "Close"); close.Click += (_, _) => dialog.Hide(); Grid.SetColumn(close, 2); header.Children.Add(close);
        body.Children.Add(header);
        ScrollViewer scroll = new() { Content = content, HorizontalContentAlignment = HorizontalAlignment.Stretch, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        body.Children.Add(scroll);
        bool saved = false;
        Button done = new() { Content = "Done", HorizontalAlignment = HorizontalAlignment.Right, Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        StackPanel actions = new() { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        if (draft is not null)
        {
            done.IsEnabled = !string.IsNullOrWhiteSpace(draft.Text); draft.TextChanged += (_, _) => done.IsEnabled = !string.IsNullOrWhiteSpace(draft.Text);
            if (restore is not null) actions.Children.Add(restore); actions.Children.Add(done);
            Grid.SetColumn(actions, 1); header.Children.Add(actions);
        }
        done.Click += (_, _) => { saved = true; dialog.Hide(); }; dialog.Content = body;
        void Resize()
        {
            body.Width = Math.Max(200, Math.Min(600, dialog.XamlRoot.Size.Width - 112));
            scroll.MaxHeight = Math.Max(160, dialog.XamlRoot.Size.Height - 260);
            bool narrow = body.Width < 480;
            Grid.SetRow(actions, narrow ? 1 : 0); Grid.SetColumn(actions, narrow ? 0 : 1); Grid.SetColumnSpan(actions, narrow ? 2 : 1);
        }
        void RootChanged(XamlRoot _, XamlRootChangedEventArgs __) => Resize();
        Resize(); dialog.XamlRoot.Changed += RootChanged;
        try { await dialog.ShowAsync(); return saved; }
        finally { dialog.XamlRoot.Changed -= RootChanged; }
    }
    private async Task DisposeMcpAsync()
    {
        await UpdateMcpAsync(); foreach (var window in mcpWindows.ToArray()) window.Close(); mcpGate.Dispose();
    }
}
