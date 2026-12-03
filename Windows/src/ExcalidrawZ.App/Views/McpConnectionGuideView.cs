using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace ExcalidrawZ.App.Views;

public sealed class McpConnectionGuideView : StackPanel
{
    private int selectedClient;
    private readonly TextBlock location = SettingsFormLayout.Text("");
    private readonly TextBox configuration = new() { AcceptsReturn = true, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontFamily = new("Cascadia Mono"), MinHeight = 160 };
    private readonly string endpoint;
    private readonly InfoBar copyError = new() { IsOpen = false, Severity = InfoBarSeverity.Warning };

    public McpConnectionGuideView(int port, bool enabled)
    {
        endpoint = $"http://127.0.0.1:{port}/mcp"; Spacing = 12;
        Children.Add(SettingsFormLayout.Text("Connect compatible MCP clients using ExcalidrawZ's local HTTP server."));
        if (!enabled) Children.Add(SettingsFormLayout.Text("Turn on MCP Server in Settings before connecting."));
        SettingsSegmentedControl clients = new("MCP client", ["Claude", "Codex", "VS Code"], segmentWidth: 102, segmentHeight: 28) { HorizontalAlignment = HorizontalAlignment.Center };
        clients.SelectionChanged += index => { selectedClient = index; UpdateClient(); };
        Children.Add(clients); AutomationProperties.SetName(configuration, "MCP configuration");
        Children.Add(location); Children.Add(configuration);
        Button copy = new() { Content = "Copy configuration", HorizontalAlignment = HorizontalAlignment.Left };
        copy.Click += (_, _) =>
        {
            try { DataPackage data = new(); data.SetText(configuration.Text); Clipboard.SetContent(data); copyError.IsOpen = false; }
            catch (System.Runtime.InteropServices.COMException) { copyError.Message = "Select the configuration and press Ctrl+C to copy it."; copyError.IsOpen = true; }
        };
        Children.Add(copy); Children.Add(copyError); UpdateClient();
    }

    private void UpdateClient()
    {
        string url = JsonSerializer.Serialize(endpoint);
        location.Text = selectedClient switch
        {
            0 => @"Claude Desktop: %APPDATA%\Claude\claude_desktop_config.json. Requires Node.js for mcp-remote. Restart Claude after saving.",
            1 => @"Codex: %USERPROFILE%\.codex\config.toml",
            _ => @"VS Code: add to .vscode\mcp.json in your workspace.",
        };
        configuration.Text = selectedClient switch
        {
            0 => "{\n  \"mcpServers\": {\n    \"excalidrawz\": {\n      \"command\": \"npx\",\n      \"args\": [\"-y\", \"mcp-remote\", " + url + "]\n    }\n  }\n}",
            1 => "[mcp_servers.excalidrawz]\nurl = " + url,
            _ => "{\n  \"servers\": {\n    \"excalidrawz\": {\n      \"type\": \"http\",\n      \"url\": " + url + "\n    }\n  }\n}",
        };
    }
}
