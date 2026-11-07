using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ExcalidrawZ.App.Views;

public sealed partial class PresentationWelcomeView : UserControl
{
    public PresentationWelcomeView() => InitializeComponent();

    public event EventHandler? UpgradeRequested;

    private void UpgradeButton_Click(object sender, RoutedEventArgs args) => UpgradeRequested?.Invoke(this, EventArgs.Empty);
}
