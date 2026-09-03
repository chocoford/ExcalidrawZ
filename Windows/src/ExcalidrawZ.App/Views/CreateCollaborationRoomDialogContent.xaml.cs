using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ExcalidrawZ.App.Views;

public sealed partial class CreateCollaborationRoomDialogContent : UserControl
{
    public CreateCollaborationRoomDialogContent()
    {
        InitializeComponent();
    }

    public event EventHandler? InputChanged;

    public string RoomName
    {
        get => RoomNameTextBox.Text.Trim();
        set
        {
            RoomNameTextBox.Text = value;
            RoomNameTextBox.SelectionStart = 0;
            RoomNameTextBox.SelectionLength = value.Length;
        }
    }

    private void RoomNameTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        InputChanged?.Invoke(this, EventArgs.Empty);
    }
}
