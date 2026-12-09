using ExcalidrawZ.Domain.Collaboration;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ExcalidrawZ.App.Views;

public sealed partial class JoinCollaborationRoomDialogContent : UserControl
{
    private bool suppliedSuggestedName;

    public JoinCollaborationRoomDialogContent()
    {
        InitializeComponent();
    }

    public event EventHandler? ValidationChanged;

    public bool CanJoin =>
        CollaborationRoomLink.TryParse(InvitationTextBox.Text, out _) &&
        !string.IsNullOrWhiteSpace(RoomNameTextBox.Text);

    public bool TryGetRoom(out CollaborationRoomLink? room)
    {
        return CollaborationRoomLink.TryParse(InvitationTextBox.Text, out room);
    }

    public string RoomName => RoomNameTextBox.Text.Trim();

    private void InvitationTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(InvitationTextBox.Text))
        {
            ValidationText.Text = string.Empty;
        }
        else if (CollaborationRoomLink.TryParse(InvitationTextBox.Text, out CollaborationRoomLink? room))
        {
            ValidationText.Text = string.Empty;
            if (!suppliedSuggestedName && room?.SuggestedName is { Length: > 0 } name)
            {
                RoomNameTextBox.Text = name;
                suppliedSuggestedName = true;
            }
        }
        else
        {
            ValidationText.Text = AppText.Get("ThisInvitationLinkOrRoom_69110f8");
        }
        ValidationChanged?.Invoke(this, EventArgs.Empty);
    }

    private void RoomNameTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        ValidationChanged?.Invoke(this, EventArgs.Empty);
    }
}
