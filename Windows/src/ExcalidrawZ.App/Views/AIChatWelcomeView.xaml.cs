using Microsoft.UI.Xaml.Controls;

namespace ExcalidrawZ.App.Views;

public sealed partial class AIChatWelcomeView : UserControl
{
    public AIChatWelcomeView() => InitializeComponent();
    public void Configure(System.Action start)
    { StartButton.Content = "Get started"; StartButton.IsEnabled = true; StartButton.Click += (_, _) => start(); }
}
