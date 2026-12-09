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
        Children.Add(SettingsFormLayout.Text(AppText.Get("ConnectCompatibleMCPClientsUsing_1ad2761")));
        if (!enabled) Children.Add(SettingsFormLayout.Text(AppText.Get("TurnOnMCPServerIn_08e5aee")));
        SettingsSegmentedControl clients = new(AppText.Get("McpClient"), ["Claude", "Codex", "VS Code"], segmentWidth: 102, segmentHeight: 28) { HorizontalAlignment = HorizontalAlignment.Center };
        clients.SelectionChanged += index => { selectedClient = index; UpdateClient(); };
        Children.Add(clients); AutomationProperties.SetName(configuration, AppText.Get("MCPConfiguration_ed6c3ce"));
        Children.Add(location); Children.Add(configuration);
        Button copy = new() { Content = AppText.Get("CopyConfiguration_6bb07de"), HorizontalAlignment = HorizontalAlignment.Left };
        copy.Click += (_, _) =>
        {
            try { DataPackage data = new(); data.SetText(configuration.Text); Clipboard.SetContent(data); copyError.IsOpen = false; }
            catch (System.Runtime.InteropServices.COMException) { copyError.Message = AppText.Get("SelectTheConfigurationAndPress_19b59fa"); copyError.IsOpen = true; }
        };
        Children.Add(copy); Children.Add(copyError); UpdateClient();
    }

    private void UpdateClient()
    {
        string url = JsonSerializer.Serialize(endpoint);
        location.Text = selectedClient switch
        {
            0 => AppText.Get("ClaudeDesktopAPPDATAClaudeClaude_1e14c20"),
            1 => AppText.Get("CodexUSERPROFILECodexConfigToml_8f39e33"),
            _ => AppText.Get("VSCodeAddToVscode_cb3e451"),
        };
        configuration.Text = selectedClient switch
        {
            0 => $$"""
                {
                  "mcpServers": {
                    "excalidrawz": {
                      "command": "npx",
                      "args": ["-y", "mcp-remote", {{url}}]
                    }
                  }
                }
                """,
            1 => $"""
                [mcp_servers.excalidrawz]
                url = {url}
                """,
            _ => $$"""
                {
                  "servers": {
                    "excalidrawz": {
                      "type": "http",
                      "url": {{url}}
                    }
                  }
                }
                """,
        };
    }
}
