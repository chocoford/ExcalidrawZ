using ExcalidrawZ.App.Views;
using ExcalidrawZ.Domain.Subscriptions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ExcalidrawZ.App;

public sealed partial class MainWindow
{
    // Use Free until a verified Windows entitlement provider is integrated.
    // User preferences, local configuration and Debug builds never grant paid access.
    private readonly SubscriptionEntitlements subscriptionEntitlements = SubscriptionEntitlements.Free;
    private ContentDialog? subscriptionUpgradeDialog;
    private SubscriptionUpgradeReason? pendingSubscriptionUpgradeReason;
    private readonly SemaphoreSlim collaborationRoomAdmissionGate = new(1, 1);

    private async Task<bool> RequireRoomRegistrationAccessAsync(string? roomId = null)
    {
        if (subscriptionEntitlements.CanSaveCollaborationRoom(
            ViewModel.CollaborationRooms.Select(room => room.RoomId), roomId)) return true;
        await ShowSubscriptionUpgradeAsync(SubscriptionUpgradeReason.SavedRoomLimit);
        return false;
    }

    private async Task<bool> RequireRoomConnectionAccessAsync(string roomId)
    {
        if (subscriptionEntitlements.CanConnectCollaborationRoom(collaborationSessions.Keys, roomId)) return true;
        await ShowSubscriptionUpgradeAsync(SubscriptionUpgradeReason.ConnectedRoomLimit);
        return false;
    }

    private async Task<bool> RequirePresentationAccessAsync()
    {
        if (subscriptionEntitlements.CanUsePresentation) return true;
        await ShowSubscriptionUpgradeAsync(SubscriptionUpgradeReason.Presentation);
        return false;
    }

    private async Task ShowSubscriptionUpgradeAsync(SubscriptionUpgradeReason reason)
    {
        if (isDisposed || subscriptionUpgradeDialog is not null || RootGrid.XamlRoot is not { } xamlRoot) return;
        if (collaborationSourceDialog is not null)
        {
            // WinUI permits one ContentDialog at a time. Present after the
            // source browser has finished its creation callback and closed.
            pendingSubscriptionUpgradeReason = reason;
            return;
        }
        SubscriptionUpgradeView content = new(reason);
        ContentDialog dialog = new()
        {
            XamlRoot = xamlRoot,
            RequestedTheme = RootGrid.ActualTheme,
            Content = content,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        dialog.Resources["ContentDialogMinWidth"] = 280d;
        dialog.Resources["ContentDialogMaxWidth"] = 544d;
        void UpdateWidth() => content.Width = Math.Max(232, Math.Min(496, xamlRoot.Size.Width - 112));
        void RootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => UpdateWidth();
        UpdateWidth();
        content.CloseRequested += (_, _) => dialog.Hide();
        dialog.Opened += (_, _) => content.FocusCloseButton();
        xamlRoot.Changed += RootChanged;
        subscriptionUpgradeDialog = dialog;
        try { await dialog.ShowAsync(); }
        finally
        {
            xamlRoot.Changed -= RootChanged;
            subscriptionUpgradeDialog = null;
        }
    }

    private async void PresentationUpgradeButton_Click(object sender, RoutedEventArgs args) =>
        await ShowSubscriptionUpgradeAsync(SubscriptionUpgradeReason.Presentation);
}
