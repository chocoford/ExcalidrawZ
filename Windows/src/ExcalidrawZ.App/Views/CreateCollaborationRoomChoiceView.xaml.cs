using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace ExcalidrawZ.App.Views;

public sealed partial class CreateCollaborationRoomChoiceView : UserControl
{
    public CreateCollaborationRoomChoiceView()
    {
        InitializeComponent();
    }

    public event EventHandler? CloseRequested;

    public bool? StartFromFile { get; private set; }

    public void FocusFirstChoice() => BlankRoomButton.Focus(FocusState.Programmatic);

    private void BlankRoom_Click(object sender, RoutedEventArgs args) => Choose(false);

    private void FromFile_Click(object sender, RoutedEventArgs args) => Choose(true);

    private void Choose(bool fromFile)
    {
        StartFromFile = fromFile;
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private void Close_Click(object sender, RoutedEventArgs args) => CloseRequested?.Invoke(this, EventArgs.Empty);

    private void Cancel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }
}
