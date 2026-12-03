using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ExcalidrawZ.App.Views;

public sealed record ConnectedAccountSettingsItem(string Id, string Name, string Provider, CloudSyncStatusView Indicator);

public sealed class ConnectedAccountsSettingsView : StackPanel
{
    private readonly SettingsFormGroup accounts = new();
    public event Action<string>? ConnectRequested;
    public event Action<string>? ReconnectRequested;
    public event Action<string>? DisconnectRequested;

    public ConnectedAccountsSettingsView(IEnumerable<(string Id, string Title, bool Available)> providers)
    {
        Spacing = 8;
        MenuFlyout menu = new();
        foreach (var provider in providers)
        {
            MenuFlyoutItem item = new() { Text = provider.Title, IsEnabled = provider.Available };
            if (!item.IsEnabled) ToolTipService.SetToolTip(item, "Coming soon");
            item.Click += (_, _) => ConnectRequested?.Invoke(provider.Id); menu.Items.Add(item);
        }
        DropDownButton add = new() { Content = "Connect", Flyout = menu, HorizontalAlignment = HorizontalAlignment.Right };
        Children.Add(SettingsFormLayout.Header("Connected Accounts", "", null, add, compact: true)); Children.Add(accounts);
        Children.Add(SettingsFormLayout.Text("Disconnecting removes this account, its linked folders, and local caches from ExcalidrawZ. Files stored in the cloud are not deleted."));
        SetAccounts([]);
    }
    public void SetAccounts(IReadOnlyList<ConnectedAccountSettingsItem> values)
    {
        accounts.Clear();
        if (values.Count == 0)
        {
            accounts.Add(SettingsFormLayout.Row("No Connected Accounts", "Connect a cloud storage provider from Linked Storage in the sidebar.", glyph: "\uE77B")); return;
        }
        foreach (var value in values)
        {
            StackPanel actions = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
            Button reconnect = new() { Content = "Reconnect" }; reconnect.Click += (_, _) => ReconnectRequested?.Invoke(value.Id); actions.Children.Add(reconnect);
            Button disconnect = new() { Content = "Disconnect", Style = (Style)Application.Current.Resources["DangerButtonStyle"] }; disconnect.Click += (_, _) => DisconnectRequested?.Invoke(value.Id); actions.Children.Add(disconnect);
            accounts.Add(SettingsFormLayout.Row(value.Name, value.Provider, actions, "\uE753", detailAccessory: value.Indicator));
        }
    }
}
