using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media.Imaging;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    private static ImageIcon CreateCloudProviderIcon(string assetName) =>
        new() { Source = new BitmapImage(new Uri($"ms-appx:///Assets/CloudStorage/{assetName}.png")) };

    private MenuFlyout CreateLinkedStorageAddFlyout(FlyoutPlacementMode placement = FlyoutPlacementMode.BottomEdgeAlignedRight)
    {
        MenuFlyout menu = new() { Placement = placement };
        MenuFlyoutItem local = new() { Text = AppText.Get("LinkLocalFolder_b823308"), Icon = new FontIcon { Glyph = "\uE8B7" } };
        local.Click += LinkLocalFolderMenuItem_Click; menu.Items.Add(local);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(new MenuFlyoutItem { Text = AppText.Get("OrCloudStorage_ae31bcd"), Style = (Style)Application.Current.Resources["MenuSectionHeaderStyle"] });
        foreach (var (id, title, icon) in CloudProviders)
        {
            MenuFlyoutItem provider = new()
            {
                Text = title, Tag = id,
                Icon = CreateCloudProviderIcon(icon),
            };
            provider.Click += CloudProvider_Click; menu.Items.Add(provider);
        }
        menu.Opening += (_, _) =>
        {
            foreach (var item in menu.Items.OfType<MenuFlyoutItem>().Where(item => item.Tag is string))
            {
                item.IsEnabled = (string)item.Tag == "googledrive" || CloudProviderConfigured((string)item.Tag);
                ToolTipService.SetToolTip(item, item.IsEnabled ? null : AppText.Get("ComingSoon_4f7d640"));
            }
        };
        return menu;
    }
}
