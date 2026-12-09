using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace ExcalidrawZ.App.Views;

public sealed class McpSettingsView : StackPanel
{
    private readonly SettingsSegmentedControl mode;
    private readonly TextBlock status = SettingsFormLayout.Text(AppText.Get("Off_ca7981b"), "SettingsCardValueStyle");
    private readonly InfoBar error = new() { IsOpen = false, Severity = InfoBarSeverity.Error, IsClosable = false };
    private readonly Border guide;
    private readonly SettingsFormGroup rows;
    private readonly Border statusRow;
    private readonly Border serverRow;
    private readonly Border modeRow;
    private bool updating;
    public event Action<bool>? EnabledChanged;
    public event Action<bool>? ModeChanged;
    public event Action<int>? PortChanged;
    public event Action? ConnectRequested;
    public event Action? ModeHelpRequested;
    public event Action? EditGuideRequested;

    public McpSettingsView(bool enabled, bool optimized, int port)
    {
        Spacing = 8;
        Button connect = new() { Content = AppText.Get("Connect_1a2303e"), FontSize = 12, MinHeight = 28, Padding = new(10, 3, 10, 3) }; connect.Click += (_, _) => ConnectRequested?.Invoke();
        Children.Add(SettingsFormLayout.Header("MCP", AppText.Get("McpSettingsSubtitle"), null, connect, compact: true));
        rows = new(); Children.Add(rows);
        ToggleSwitch toggle = new() { IsOn = enabled, OnContent = "", OffContent = "" };
        toggle.Toggled += (_, _) => EnabledChanged?.Invoke(toggle.IsOn);
        serverRow = SettingsFormLayout.Row(AppText.Get("MCPServer_960e444"), AppText.Get("AllowExternalAIAppsTo_8920208"), toggle); rows.Add(serverRow);
        mode = new(AppText.Get("InteractionMode_ea6eabf"),
            [AppText.Get("McpModeBasic"), AppText.Get("McpModeOptimized")], optimized ? 1 : 0, segmentWidth: 82);
        Button help = new() { Content = new FontIcon { Glyph = "\uE897", FontSize = 13 }, Width = 20, Height = 20, MinWidth = 0, MinHeight = 0, Padding = new(0), Style = (Style)Application.Current.Resources["SubtleButtonStyle"] };
        AutomationProperties.SetName(help, AppText.Get("LearnAboutBasicAndOptimized_a4ddb54"));
        ToolTipService.SetToolTip(help, AppText.Get("LearnWhatBasicAndOptimized_3291a15"));
        help.Click += (_, _) => ModeHelpRequested?.Invoke();
        modeRow = SettingsFormLayout.Row(AppText.Get("InteractionMode_ea6eabf"), "", mode, labelAccessory: help); rows.Add(modeRow);
        Button edit = new() { Content = AppText.Get("MenuEdit"), FontSize = 12, MinHeight = 28, Padding = new(10, 3, 10, 3) }; edit.Click += (_, _) => EditGuideRequested?.Invoke();
        guide = SettingsFormLayout.Row(AppText.Get("ReadMe_e09b5a2"), "", edit, "\uE8A5");
        statusRow = SettingsFormLayout.Row(AppText.Get("Status_920e413"), "", status);
        rows.Add(guide); rows.Add(statusRow);
        error.Visibility = Visibility.Collapsed; Children.Add(error);
        NumberBox portControl = new() { Minimum = 1024, Maximum = 65535, Value = port, Width = 160, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
        portControl.ValueChanged += (_, _) =>
        {
            if (double.IsFinite(portControl.Value) && portControl.Value >= 1024 && portControl.Value <= 65535 && portControl.Value == Math.Truncate(portControl.Value)) PortChanged?.Invoke((int)portControl.Value);
        };
        Children.Add(new Expander { Header = AppText.Get("Advanced_9f088db"), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Content = SettingsFormLayout.Row(AppText.Get("Port_72e9a59"), AppText.Get("LocalHTTPEndpointForCompatible_bb5ffa7"), portControl) });
        mode.SelectionChanged += _ => { if (!updating) ModeChanged?.Invoke(mode.SelectedIndex == 1); UpdateMode(); };
        UpdateMode();
    }

    public void SetOptimized(bool optimized)
    { updating = true; mode.SelectedIndex = optimized ? 1 : 0; updating = false; UpdateMode(); }
    private void UpdateMode()
    {
        // Remove the row and its separator together when Optimized is selected.
        rows.Clear();
        rows.Add(serverRow); rows.Add(modeRow);
        if (mode.SelectedIndex == 0) rows.Add(guide);
        rows.Add(statusRow);
    }
    public void SetStatus(bool running, string? failure)
    {
        status.Text = failure is not null ? AppText.Get("Failed_031a8f0") : running ? AppText.Get("Running_f4ccae2") : AppText.Get("Off_ca7981b");
        status.Style = (Style)Application.Current.Resources[failure is not null ? "SettingsErrorValueStyle" : running ? "SettingsSuccessValueStyle" : "SettingsCardValueStyle"];
        error.Message = failure ?? ""; error.IsOpen = failure is not null; error.Visibility = failure is null ? Visibility.Collapsed : Visibility.Visible;
    }
}
