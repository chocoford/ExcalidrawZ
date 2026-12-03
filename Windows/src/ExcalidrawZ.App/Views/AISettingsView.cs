using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace ExcalidrawZ.App.Views;

/// <summary>Mirrors AISettingsView's disabled/info and enabled/tabbed states.</summary>
public sealed class AISettingsView : StackPanel
{
    private readonly bool serviceAvailable;
    private readonly Func<bool, Task<bool>> changeService;
    private readonly Func<FrameworkElement, FrameworkElement> usage;
    private readonly Func<FrameworkElement> general, mcp, account;
    private bool enabled, changingService, mcpOnly;
    private string selectedTab = "Usage";
    private SettingsSegmentedControl? displayedTabs;
    private readonly InfoBar error = new() { IsOpen = false, Severity = InfoBarSeverity.Error };

    public AISettingsView(bool serviceAvailable, bool enabled, Func<bool, Task<bool>> changeService,
        Func<FrameworkElement, FrameworkElement> usage, Func<FrameworkElement> general, Func<FrameworkElement> mcp, Func<FrameworkElement> account)
    {
        this.serviceAvailable = serviceAvailable; this.enabled = enabled; this.changeService = changeService;
        this.usage = usage; this.general = general; this.mcp = mcp; this.account = account;
        Spacing = 16; Render();
    }

    internal void SetServiceEnabled(bool value) { enabled = value; selectedTab = value ? "Usage" : "Info"; Render(); }

    private SettingsSegmentedControl Tabs()
    {
        string[] names = ["Usage", "Settings", "Info"];
        SettingsSegmentedControl tabs = new("AI settings tabs", names, Array.IndexOf(names, selectedTab));
        displayedTabs = tabs;
        tabs.SelectionChanged += index =>
        {
            bool keyboard = tabs.ContainsKeyboardFocus;
            selectedTab = names[index]; error.IsOpen = false; Render();
            if (keyboard) displayedTabs?.FocusSelectedWhenLoaded();
        };
        return tabs;
    }

    private void Render()
    {
        Children.Clear();
        if (mcpOnly && !enabled)
        {
            Button back = new() { Content = "← AI Data & Privacy", HorizontalAlignment = HorizontalAlignment.Left, Style = (Style)Application.Current.Resources["SubtleButtonStyle"] };
            back.Click += (_, _) => { mcpOnly = false; Render(); }; Children.Add(back); Children.Add(mcp()); return;
        }
        string tab = enabled ? selectedTab : "Info";
        if (tab == "Usage") { Children.Add(usage(Tabs())); if (error.IsOpen) Children.Add(error); return; }
        string title = tab switch { "Usage" => "AI Usage", "Settings" => "AI Settings", _ => "AI Data & Privacy" };
        string subtitle = tab switch
        {
            "Usage" => "Review your AI credits and activity.",
            "Settings" => "Choose the defaults AI Chat uses when starting or regenerating conversations.",
            _ => "Service details, data handling, controls, and policy links for ExcalidrawZ AI.",
        };
        Children.Add(SettingsFormLayout.Header(title, subtitle, tab switch { "Usage" => "\uE9D9", "Settings" => "\uE713", _ => "\uE946" }, enabled ? Tabs() : null));
        if (error.IsOpen) Children.Add(error);
        if (tab == "Info") BuildInformation();
        else
        {
            Children.Add(new SettingsFormGroup(ServiceRow(), general())); Children.Add(mcp()); Children.Add(account());
        }
    }

    private Border ServiceRow()
    {
        ComboBox mode = new() { MinWidth = 180, IsEnabled = !changingService };
        mode.Items.Add(new ComboBoxItem { Content = "None" });
        mode.Items.Add(new ComboBoxItem { Content = "ExcalidrawZ AI", IsEnabled = serviceAvailable });
        mode.Items.Add(new ComboBoxItem { Content = "BYOK", IsEnabled = false });
        // Set the selection only after Items exist; never request credentials/data while off.
        mode.SelectedIndex = enabled ? 1 : 0;
        ToolTipService.SetToolTip(mode, serviceAvailable ? "Choose an AI service. BYOK is coming soon." : "Coming soon");
        mode.SelectionChanged += async (_, _) =>
        {
            bool requested = mode.SelectedIndex == 1;
            if (changingService || requested == enabled) return;
            changingService = true; mode.IsEnabled = false; error.IsOpen = false;
            try
            {
                enabled = await changeService(requested);
                selectedTab = enabled ? "Usage" : "Info";
            }
            catch (OperationCanceledException) { }
            catch (Exception exception) { error.Message = exception.Message; error.IsOpen = true; }
            finally { changingService = false; Render(); }
        };
        return SettingsFormLayout.Row("AI Service", "", mode);
    }

    private void BuildInformation()
    {
        SettingsFormGroup rows = new();
        if (!enabled) rows.Add(ServiceRow());
        (string Glyph, string Title, string Message)[] information =
        [
            ("\uE753", "Cloud AI service", "AI chat is provided through ExcalidrawZ cloud AI services. Requests are processed online rather than entirely on this device."),
            ("\uE898", "What can be sent", "When you use AI, your prompt, relevant canvas content, tool calls and results, selected model, and attached images may be sent as needed to answer your request."),
            ("\uE8A5", "File access", "Your files are not uploaded wholesale. AI only receives content involved in the request, such as the active canvas data or specific results returned by tools."),
            ("\uE713", "Model providers", "Depending on the selected model, requests may be routed to third-party model providers such as OpenAI, Anthropic, or Google."),
            ("\uE8D7", "BYOK", "Basic sends your key and AI content directly to your provider. Optimized sends them through ExcalidrawZ servers. Your provider bills model usage; platform services in Optimized may also use ExcalidrawZ credits."),
            ("\uE9E9", "User controls", "You can turn AI features off at any time. When off, ExcalidrawZ will not send AI requests or refresh AI account and credits data."),
            ("\uE770", "Local AI models", "Local providers such as Ollama are not supported yet."),
        ];
        foreach (var row in information) rows.Add(SettingsFormLayout.Row(row.Title, row.Message, glyph: row.Glyph));
        StackPanel links = new() { Orientation = Orientation.Horizontal, Spacing = 14 };
        links.Children.Add(new HyperlinkButton { Content = "Privacy Policy", NavigateUri = new("https://excalidrawz.chocoford.com/privacy/"), Padding = new(0), MinHeight = 24, FontSize = 12 });
        links.Children.Add(new HyperlinkButton { Content = "Terms of Use", NavigateUri = new("https://excalidrawz.chocoford.com/terms/"), Padding = new(0), MinHeight = 24, FontSize = 12 });
        rows.Add(SettingsFormLayout.Row("Policies", "Review the current Privacy Policy and Terms of Use for details about AI data processing, service providers, subscriptions, and usage terms.", glyph: "\uE8A5", detailAccessory: links));
        Children.Add(rows);
        if (!enabled)
        {
            StackPanel footer = new() { Spacing = 6, Margin = new(12, 0, 12, 0) };
            footer.Children.Add(SettingsFormLayout.Text("When off, ExcalidrawZ will not send AI requests or refresh AI account and credits data."));
            if (!serviceAvailable) footer.Children.Add(SettingsFormLayout.Text("Coming soon"));
            // Basic MCP is independent of AI availability (macOS also has a direct MCP route).
            HyperlinkButton openMcp = new() { Content = "MCP settings", HorizontalAlignment = HorizontalAlignment.Left, Padding = new(0), FontSize = 12 };
            openMcp.Click += (_, _) => { mcpOnly = true; Render(); };
            footer.Children.Add(openMcp); Children.Add(footer);
        }
    }
}
