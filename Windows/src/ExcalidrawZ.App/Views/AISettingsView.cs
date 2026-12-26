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
    private readonly Func<Task>? manageByok;
    private readonly Func<bool>? isByokSelected;
    private readonly Func<Func<bool, Task>, FrameworkElement>? byokIntegration;
    private readonly Func<bool, Task>? changeByokIntegration;
    private bool enabled, changingService, mcpOnly;
    private string selectedTab = "Usage";
    private SettingsSegmentedControl? displayedTabs;
    private readonly InfoBar error = new() { IsOpen = false, Severity = InfoBarSeverity.Error };

    public AISettingsView(bool serviceAvailable, bool enabled, Func<bool, Task<bool>> changeService,
        Func<FrameworkElement, FrameworkElement> usage, Func<FrameworkElement> general, Func<FrameworkElement> mcp, Func<FrameworkElement> account,
        Func<Task>? manageByok = null, Func<bool>? isByokSelected = null,
        Func<Func<bool, Task>, FrameworkElement>? byokIntegration = null, Func<bool, Task>? changeByokIntegration = null)
    {
        this.serviceAvailable = serviceAvailable; this.enabled = enabled; this.changeService = changeService;
        this.usage = usage; this.general = general; this.mcp = mcp; this.account = account;
        this.manageByok = manageByok; this.isByokSelected = isByokSelected;
        this.byokIntegration = byokIntegration; this.changeByokIntegration = changeByokIntegration;
        Spacing = 16; Render();
    }

    private async Task ChangeByokAsync(bool optimized)
    {
        if (changingService || changeByokIntegration is null) return;
        changingService = true; error.IsOpen = false;
        try { await changeByokIntegration(optimized); }
        catch (OperationCanceledException) { }
        catch (Exception exception) { error.Message = exception.Message; error.IsOpen = true; }
        finally { changingService = false; Render(); }
    }

    internal void SetServiceEnabled(bool value) { enabled = value; selectedTab = value ? "Usage" : "Info"; Render(); }

    private SettingsSegmentedControl Tabs()
    {
        string[] names = ["Usage", "Settings", "Info"];
        SettingsSegmentedControl tabs = new(AppText.Get("AISettings_377c481"), names, Array.IndexOf(names, selectedTab));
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
            Button back = new() { Content = AppText.Get("AIDataPrivacy_2263803"), HorizontalAlignment = HorizontalAlignment.Left, Style = (Style)Application.Current.Resources["SubtleButtonStyle"] };
            back.Click += (_, _) => { mcpOnly = false; Render(); }; Children.Add(back); Children.Add(mcp()); return;
        }
        string tab = enabled ? selectedTab : "Info";
        if (tab == "Usage") { Children.Add(usage(Tabs())); if (error.IsOpen) Children.Add(error); return; }
        string title = tab switch { "Usage" => AppText.Get("AIUsage_c597138"), "Settings" => AppText.Get("AISettings_a8e5e2c"), _ => AppText.Get("AIDataPrivacy_6944fb6") };
        string subtitle = tab switch
        {
            "Usage" => AppText.Get("ReviewYourAICreditsAnd_31c6606"),
            "Settings" => AppText.Get("ChooseTheDefaultsAIChat_510ec41"),
            _ => AppText.Get("ServiceDetailsDataHandlingControls_f320945"),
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
        mode.Items.Add(new ComboBoxItem { Content = AppText.Get("NoMargins") });
        mode.Items.Add(new ComboBoxItem { Content = AppText.Get("ExcalidrawZAI_ee5f8ab"), IsEnabled = serviceAvailable });
        mode.Items.Add(new ComboBoxItem { Content = "BYOK", IsEnabled = manageByok is not null });
        // Set the selection only after Items exist; never request credentials/data while off.
        mode.SelectedIndex = isByokSelected?.Invoke() == true ? 2 : enabled ? 1 : 0;
        ToolTipService.SetToolTip(mode, serviceAvailable || manageByok is not null ? AppText.Get("AIService_6c8652a") : AppText.Get("ComingSoon_4f7d640"));
        mode.SelectionChanged += async (_, _) =>
        {
            bool requested = mode.SelectedIndex == 1;
            bool direct = isByokSelected?.Invoke() == true;
            if (changingService || mode.SelectedIndex == (direct ? 2 : enabled ? 1 : 0)) return;
            changingService = true; mode.IsEnabled = false; error.IsOpen = false;
            try
            {
                if (mode.SelectedIndex == 2 && manageByok is not null)
                {
                    await manageByok();
                    if (isByokSelected?.Invoke() == true) enabled = false;
                }
                else enabled = await changeService(requested);
                selectedTab = enabled ? "Usage" : "Info";
            }
            catch (OperationCanceledException) { }
            catch (Exception exception) { error.Message = exception.Message; error.IsOpen = true; }
            finally { changingService = false; Render(); }
        };
        return SettingsFormLayout.Row(AppText.Get("AIService_6c8652a"), "", mode);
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
        if (manageByok is not null)
        {
            Button connections = new() { Content = AppText.Get("ByokConnectionsTitle") };
            connections.Click += async (_, _) =>
            {
                if (changingService) return;
                changingService = true;
                try { await manageByok(); if (isByokSelected?.Invoke() == true) enabled = false; }
                catch (Exception exception) { error.Message = exception.Message; error.IsOpen = true; }
                finally { changingService = false; Render(); }
            };
            rows.Add(SettingsFormLayout.Row("BYOK", "", connections));
            if (isByokSelected?.Invoke() == true && byokIntegration is not null) rows.Add(byokIntegration(ChangeByokAsync));
        }
        StackPanel links = new() { Orientation = Orientation.Horizontal, Spacing = 14 };
        links.Children.Add(new HyperlinkButton { Content = AppText.Get("PrivacyPolicy_506ff39"), NavigateUri = new("https://excalidrawz.chocoford.com/privacy/"), Padding = new(0), MinHeight = 24, FontSize = 12 });
        links.Children.Add(new HyperlinkButton { Content = AppText.Get("TermsOfUse_12a0015"), NavigateUri = new("https://excalidrawz.chocoford.com/terms/"), Padding = new(0), MinHeight = 24, FontSize = 12 });
        rows.Add(SettingsFormLayout.Row(AppText.Get("Policies_d3ad1f1"), AppText.Get("ReviewTheCurrentPrivacyPolicy_f25d4b1"), glyph: "\uE8A5", detailAccessory: links));
        Children.Add(rows);
        if (!enabled && isByokSelected?.Invoke() != true)
        {
            StackPanel footer = new() { Spacing = 6, Margin = new(12, 0, 12, 0) };
            footer.Children.Add(SettingsFormLayout.Text(AppText.Get("WhenOffExcalidrawZWillNot_6722f0f")));
            if (!serviceAvailable && manageByok is null) footer.Children.Add(SettingsFormLayout.Text(AppText.Get("ComingSoon_4f7d640")));
            // Basic MCP is independent of AI availability (macOS also has a direct MCP route).
            HyperlinkButton openMcp = new() { Content = AppText.Get("MCPSettings_c63c58c"), HorizontalAlignment = HorizontalAlignment.Left, Padding = new(0), FontSize = 12 };
            openMcp.Click += (_, _) => { mcpOnly = true; Render(); };
            footer.Children.Add(openMcp); Children.Add(footer);
        }
    }
}
