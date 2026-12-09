using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ExcalidrawZ.App.Views;

public sealed partial class PresentationWelcomeView : UserControl
{
    public PresentationWelcomeView()
    {
        InitializeComponent();
        WelcomeCaption.Text = AppText.Get("Presentation_5d5ee15").ToUpper(CultureInfo.GetCultureInfo(AppText.Language));
    }

    public event EventHandler? UpgradeRequested;

    private void UpgradeButton_Click(object sender, RoutedEventArgs args) => UpgradeRequested?.Invoke(this, EventArgs.Empty);
}
