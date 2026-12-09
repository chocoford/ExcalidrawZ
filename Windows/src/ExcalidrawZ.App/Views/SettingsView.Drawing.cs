using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using ExcalidrawZ.Domain.Preferences;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace ExcalidrawZ.App.Views;

public sealed partial class SettingsView
{
    private bool freehandAutoCloseSupported;
    private FrameworkElement? freehandAutoCloseSection;

    internal void SetFreehandAutoCloseSupported(bool supported)
    {
        freehandAutoCloseSupported = supported;
        if (freehandAutoCloseSection is { } section)
            section.Visibility = supported ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string ToolTitle(string tool) => AppText.Get($"Tool_{tool}");

    private void BuildExcalidraw()
    {
        var toolbar = Section(AppText.Get("ToolbarOrder_e2386f6"));
        ObservableCollection<ToolbarSettingsItem> order = new(Preferences.ToolOrder.Select((tool, index) =>
        {
            string asset = tool switch { "embeddable" => "embed", "magicframe" => "magic", _ => tool };
            return new ToolbarSettingsItem(tool, ToolTitle(tool),
                new Uri($"ms-appx:///Assets/Toolbar/{asset}.png"), ToolShortcut(tool, index));
        }));
        ListView list = new()
        {
            ItemsSource = order, CanDragItems = true, CanReorderItems = true, AllowDrop = true,
            ItemTemplate = (DataTemplate)Resources["ToolbarOrderItemTemplate"],
            ItemsPanel = (ItemsPanelTemplate)Resources["ToolbarOrderItemsPanel"],
            SelectionMode = ListViewSelectionMode.Single,
        };
        AutomationProperties.SetName(list, AppText.Get("ToolbarOrder_e2386f6"));
        bool suppressBringIntoView = false;
        list.BringIntoViewRequested += (_, args) =>
        {
            if (suppressBringIntoView) args.Handled = true;
        };
        list.ItemContainerStyle = new Style(typeof(ListViewItem)) { Setters = { new Setter(Control.MinHeightProperty, 32d), new Setter(Control.PaddingProperty, new Thickness(12, 0, 12, 0)), new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch) } };
        toolbar.Children.Add(new SettingsFormGroup(list));
        StackPanel actions = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
        Button up = IconCommand(AppText.Get("MoveToolUp_637e093"), "\uE74A", null);
        Button down = IconCommand(AppText.Get("MoveToolDown_e27a2a7"), "\uE74B", null);
        up.Style = down.Style = Resource<Style>("SubtleButtonStyle");
        up.Click += (_, _) => Move(-1);
        down.Click += (_, _) => Move(1);
        actions.Children.Add(up);
        actions.Children.Add(down);
        list.DragItemsCompleted += (_, _) => CommitOrder();
        var reset = Command(AppText.Get("Reset_daee760"), () =>
        {
            Preferences.ToolOrder = AppPreferences.DefaultToolOrder.ToArray();
            SavePreferences();
            Navigate("excalidraw");
        }, "\uE777");
        toolbar.Children[0] = SettingsFormLayout.Header(AppText.Get("ToolbarOrder_e2386f6"), "", null, reset, compact: true);
        toolbar.Children.Add(actions);
        list.SelectionChanged += (_, _) => UpdateMoveButtons();
        UpdateMoveButtons();

        void UpdateMoveButtons()
        {
            up.IsEnabled = list.SelectedIndex > 0;
            down.IsEnabled = list.SelectedIndex >= 0 && list.SelectedIndex < order.Count - 1;
        }
        void Move(int direction)
        {
            int index = list.SelectedIndex;
            if (index < 0 || index + direction < 0 || index + direction >= order.Count) return;
            // Reordering must not ask the ListView to reveal the moved item.
            suppressBringIntoView = true;
            order.Move(index, index + direction);
            list.SelectedIndex = index + direction;
            CommitOrder();
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
                () => suppressBringIntoView = false);
        }
        void CommitOrder()
        {
            Preferences.ToolOrder = order.Select(item => item.Id).ToArray();
            SavePreferences();
            for (int index = 0; index < order.Count; index++)
                order[index].Shortcut = ToolShortcut(order[index].Id, index);
            UpdateMoveButtons();
        }

        var freehand = Section("");
        freehandAutoCloseSection = freehand;
        freehand.Visibility = freehandAutoCloseSupported ? Visibility.Visible : Visibility.Collapsed;
        ToggleSwitch autoClose = new() { IsOn = Preferences.FreehandAutoCloseEnabled };
        autoClose.Toggled += (_, _) =>
        {
            Preferences.FreehandAutoCloseEnabled = autoClose.IsOn;
            SavePreferences();
        };
        string autoCloseTitle = AppText.Get("FreehandAutoCloseTitle");
        AutomationProperties.SetName(autoClose, autoCloseTitle);
        Row(freehand, autoCloseTitle, AppText.Get("FreehandAutoCloseDescription"), autoClose);

        BuildDrawingPanel();
    }

    private static string ToolShortcut(string tool, int index) => index < 10 && tool != "lasso"
        ? ((index + 1) % 10).ToString(CultureInfo.InvariantCulture) : "";
}

public sealed class ToolbarSettingsItem(string id, string title, Uri iconUri, string shortcut) : ObservableObject
{
    private string shortcut = shortcut;
    public string Id { get; } = id;
    public string Title { get; } = title;
    public Uri IconUri { get; } = iconUri;
    public string Shortcut
    {
        get => shortcut;
        set => SetProperty(ref shortcut, value);
    }
}
