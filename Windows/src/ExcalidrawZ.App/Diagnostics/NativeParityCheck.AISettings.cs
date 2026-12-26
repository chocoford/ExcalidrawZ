#if DEBUG
using ExcalidrawZ.App.Views;
using ExcalidrawZ.App.ViewModels;
using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace ExcalidrawZ.App.Diagnostics;

internal static partial class NativeParityCheck
{
    private static async Task CheckAiSettingsAsync(Grid root)
    {
        int usageCalls = 0, accountCalls = 0, serviceChanges = 0, connectCalls = 0, guideCalls = 0, helpCalls = 0;
        bool? toggleValue = null, modeValue = null; int? portValue = null;
        McpSettingsView Mcp()
        {
            McpSettingsView mcp = new(false, false, 8490);
            mcp.EnabledChanged += value => toggleValue = value; mcp.ModeChanged += value => modeValue = value;
            mcp.PortChanged += value => portValue = value;
            mcp.ConnectRequested += () => connectCalls++; mcp.EditGuideRequested += () => guideCalls++; mcp.ModeHelpRequested += () => helpCalls++;
            return mcp;
        }
        AISettingsView Make(bool available, bool enabled) => new(available, enabled, value => { serviceChanges++; return Task.FromResult(value); },
            tabs => { usageCalls++; return new StackPanel { Children = { tabs, new TextBlock { Text = "Synthetic usage" } } }; },
            () => new TextBlock { Text = "Synthetic model" }, Mcp,
            () => { accountCalls++; return new TextBlock { Text = "Synthetic account" }; });
        void Attach(FrameworkElement view)
        {
            root.Children.Clear(); root.Children.Add(new ScrollViewer { Content = view, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalContentAlignment = HorizontalAlignment.Stretch });
        }
        var disabled = Make(false, false); Attach(disabled); await Layout(root);
        Check(Descendants<TextBlock>(disabled).Any(text => text.Text == "AI Data & Privacy"), "AI off must initially show Data & Privacy.");
        Check(!Descendants<ToggleButton>(disabled).Any() && usageCalls == 0 && accountCalls == 0, "AI off must not expose tabs or initialize usage/account content.");
        string[] privacyTitles = ["Cloud AI service", "What can be sent", "File access", "Model providers", "BYOK", "User controls", "Local AI models", "Policies"];
        foreach (string title in privacyTitles) Check(Descendants<TextBlock>(disabled).Any(text => text.Text == title), $"AI information is missing {title}.");
        Check(Descendants<HyperlinkButton>(disabled).Count(button => button.NavigateUri is not null) == 2, "AI policy links are missing.");
        Check(Descendants<SettingsFormGroup>(disabled).Count() == 1, "AI information must use one grouped form, not individual setting cards.");
        var service = Descendants<ComboBox>(disabled).Single();
        Check(service.SelectedIndex == 0 && service.Items.OfType<ComboBoxItem>().Skip(1).All(item => !item.IsEnabled), "Unavailable AI/BYOK must stay disabled, with None selected.");
        CheckButtonsInside(root, "AI information");
        if (root.RequestedTheme == ElementTheme.Dark && root.Width == 800) await RenderAiSettingsAsync(root, "info");
        Invoke(Descendants<HyperlinkButton>(disabled).Single(button => Equals(button.Content, "MCP settings"))); await Layout(root);
        var mcp = Descendants<McpSettingsView>(disabled).Single();
        Check(!Descendants<ToggleButton>(disabled).Any(button => Equals(button.Content, "Usage")), "Direct MCP access must not enable the AI tabs.");
        Descendants<ToggleSwitch>(mcp).Single().IsOn = true;
        var mode = Descendants<SettingsSegmentedControl>(mcp).Single(); mode.SelectedIndex = 1;
        Check(toggleValue == true && modeValue == true, "MCP controls did not dispatch their actual values.");
        mcp.SetOptimized(false); await Layout(root);
        Check(mode.SelectedIndex == 0 && modeValue == true, "Resetting a gated MCP mode must not dispatch another change.");
        Descendants<Expander>(mcp).Single().IsExpanded = true; await Layout(root);
        Descendants<NumberBox>(mcp).Single().Value = 8491; Check(portValue == 8491, "MCP port changes were not forwarded.");
        Invoke(Descendants<Button>(mcp).Single(button => Equals(button.Content, "Connect")));
        Invoke(Descendants<Button>(mcp).Single(button => Equals(button.Content, "Edit")));
        Invoke(Descendants<Button>(mcp).Single(button => AutomationProperties.GetName(button) == "Learn about Basic and Optimized MCP modes"));
        Check(connectCalls == 1 && guideCalls == 1 && helpCalls == 1, "MCP guide/help actions were not wired.");
        mcp.SetStatus(true, null); Check(Descendants<TextBlock>(mcp).Any(text => text.Text == "Running"), "MCP runtime status did not update.");
        CheckButtonsInside(root, "MCP settings");
        Descendants<Expander>(mcp).Single().IsExpanded = false; await Layout(root);
        if (root.RequestedTheme == ElementTheme.Dark && root.Width == 800) await RenderAiSettingsAsync(root, "mcp");
        Invoke(Descendants<Button>(disabled).Single(button => Equals(button.Content, "← AI Data & Privacy"))); await Layout(root);
        Check(Descendants<TextBlock>(disabled).Any(text => text.Text == "AI Data & Privacy") && serviceChanges == 0, "Returning from MCP changed the AI service state.");

        var enabled = Make(true, true); Attach(enabled); await Layout(root);
        Check(usageCalls == 1 && Descendants<ToggleButton>(enabled).Count() == 3, "Enabled AI must start with Usage and three tabs.");
        var tabs = Descendants<SettingsSegmentedControl>(enabled).Single();
        Check(Math.Abs(tabs.ActualWidth - 226) < 1 && Math.Abs(tabs.ActualHeight - 32) < 1, "AI tab strip must share the macOS 72x26 segments, 2-DIP gaps and 3-DIP capsule inset.");
        Invoke(Descendants<ToggleButton>(enabled).Single(button => Equals(button.Content, "Settings"))); await Layout(root);
        Check(accountCalls == 1 && Descendants<McpSettingsView>(enabled).Count() == 1, "AI Settings must group service/model, MCP, then Account.");
        CheckButtonsInside(root, "AI Settings");
        Invoke(Descendants<ToggleButton>(enabled).Single(button => Equals(button.Content, "Info"))); await Layout(root);
        Check(!Descendants<ComboBox>(enabled).Any(), "Enabled Info must not repeat the service picker.");
        Invoke(Descendants<ToggleButton>(enabled).Single(button => Equals(button.Content, "Settings"))); await Layout(root);
        service = Descendants<ComboBox>(enabled).Single(combo => AutomationProperties.GetName(combo) == "AI Service"); service.SelectedIndex = 0; await Layout(root);
        Check(serviceChanges == 1 && !Descendants<ToggleButton>(enabled).Any() && Descendants<TextBlock>(enabled).Any(text => text.Text == "AI Data & Privacy"), "Selecting None must return to disabled Info without tab content.");

        McpConnectionGuideView connection = new(8491, false); Attach(connection); await Layout(root);
        var config = Descendants<TextBox>(connection).Single(box => AutomationProperties.GetName(box) == "MCP configuration");
        Check(config.Text.Contains("mcp-remote", StringComparison.Ordinal) && config.Text.Contains("8491/mcp", StringComparison.Ordinal), "Claude configuration must use the selected local port and stdio bridge.");
        Invoke(Descendants<ToggleButton>(connection).Single(button => Equals(button.Content, "Codex"))); Check(config.Text.Contains("[mcp_servers.excalidrawz]", StringComparison.Ordinal), "Codex MCP connection configuration is missing.");
        Invoke(Descendants<ToggleButton>(connection).Single(button => Equals(button.Content, "VS Code"))); Check(config.Text.Contains("\"type\": \"http\"", StringComparison.Ordinal), "VS Code MCP connection configuration is missing.");
        CheckButtonsInside(root, "MCP connection guide");

        var response = new JsonObject { ["transactions"] = new JsonArray(new JsonObject
        {
            ["id"] = "request-a", ["createdAt"] = DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture), ["amount"] = -10,
            ["type"] = "consume", ["userMetadata"] = "{\"fileName\":\"Drawing A\",\"fileID\":\"abc123456\"}",
        }), ["totalCount"] = 25 };
        var parsed = AIUsagePage.Parse(response);
        Check(parsed.TotalCount == 25 && parsed.Transactions.Single().FileLabel == "Drawing A", "AI activity must decode the macOS transaction metadata and total count.");
        List<AIUsageTransaction> history = [parsed.Transactions[0], new("b", DateTimeOffset.Now, -5, "consume", null, "Drawing A", "abc123456"), new("purchase", DateTimeOffset.Now, 100, "purchase", null, "Drawing A", "abc123456")];
        history.AddRange(Enumerable.Range(0, 22).Select(index => new AIUsageTransaction("old" + index, DateTimeOffset.Now.AddDays(-8), -1, "consume", null, "Old drawing", "old")));
        AIUsageSettingsView usage = new(new SettingsSegmentedControl("AI settings tabs", ["Usage", "Settings", "Info"]), () => Task.CompletedTask);
        Attach(usage); usage.SetCredits(75, 100, 50, 25, null); usage.SetTransactions(history, 25, true); await Layout(root);
        var gauge = Descendants<AIUsageGauge>(usage).Single();
        Check(Math.Abs(gauge.ActualWidth - 176) < 1 && Math.Abs(gauge.ActualHeight - 106) < 1 && Descendants<TextBlock>(gauge).Any(text => text.Text == 0.5.ToString("P0", CultureInfo.CurrentCulture)), "Usage must render the 176x106 half gauge with purchased credits included in its denominator.");
        var chart = Descendants<Grid>(usage).Single(grid => AutomationProperties.GetName(grid) == "Daily credits, last 7 days");
        Check(Math.Abs(chart.ActualHeight - 120) < 1 && Descendants<Microsoft.UI.Xaml.Shapes.Rectangle>(chart).Count() == 7, "Usage must render the seven-day, 120-DIP chart.");
        Check(Descendants<Microsoft.UI.Xaml.Shapes.Rectangle>(chart).Any(bar => AutomationProperties.GetName(bar).EndsWith(": 15 credits", StringComparison.Ordinal)), "Daily usage must exclude purchases and transactions outside the last seven local days.");
        Invoke(Descendants<Button>(usage).Single(button => Equals(button.Content, "Load more"))); await Layout(root);
        Check(Descendants<TextBlock>(usage).Any(text => text.Text == "Showing 25 of 25 transactions"), "Usage must retain the recent activity pagination.");
        Descendants<SettingsSegmentedControl>(usage).Single(control => AutomationProperties.GetName(control) == "Activity View").SelectedIndex = 1; await Layout(root);
        var recent = Descendants<ToggleButton>(usage).Single(button => Equals(button.Content, "Recent"));
        var recentSurface = Descendants<Border>(recent).Single(border => border.Name == "Surface");
        Check(recent.IsChecked == false && recentSurface.Background is Microsoft.UI.Xaml.Media.SolidColorBrush brush && brush.Color.A == 0, "The previous activity segment retained its selected fill.");
        Check(Descendants<TextBlock>(usage).Any(text => text.Text == "15 credits") && Descendants<TextBlock>(usage).Any(text => text.Text == "2 requests"), "Files grouping must aggregate only consumption requests.");
        CheckButtonsInside(root, "AI Usage");
        if (root.RequestedTheme == ElementTheme.Dark && root.Width == 800) await RenderAiSettingsAsync(root, "usage");
    }
}
#endif
