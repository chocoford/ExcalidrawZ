using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace ExcalidrawZ.App.Views;

public enum SubscriptionUpgradeReason
{
    SavedRoomLimit,
    ConnectedRoomLimit,
    Presentation,
}

public sealed partial class SubscriptionUpgradeView : UserControl
{
    public SubscriptionUpgradeView(SubscriptionUpgradeReason reason)
    {
        InitializeComponent();
        (ReasonTitle.Text, ReasonDescription.Text) = reason switch
        {
            SubscriptionUpgradeReason.SavedRoomLimit => ("More room for collaboration",
                "Free includes one saved collaboration room. Remove a room from your list to create or join another, or use Starter and above for unlimited rooms."),
            SubscriptionUpgradeReason.ConnectedRoomLimit => ("Connect to more rooms",
                "Free supports one connected room at a time. Disconnect the current room from its menu to open another, or use Starter and above for unlimited connections."),
            SubscriptionUpgradeReason.Presentation => ("Present your drawings",
                "Turn canvas frames into slides, add transitions and speaker notes, and present in a dedicated window. Presentation is included with Starter and above."),
            _ => throw new ArgumentOutOfRangeException(nameof(reason)),
        };
    }

    public event EventHandler? CloseRequested;
    public void FocusCloseButton() => DoneButton.Focus(FocusState.Programmatic);
    private void Close_Click(object sender, RoutedEventArgs args) => CloseRequested?.Invoke(this, EventArgs.Empty);
    private void Close_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }
}
