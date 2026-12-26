using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ExcalidrawZ.App.Views;

public sealed partial class MathInsertView
{
    public void ConfigureGeneration(Func<string, CancellationToken, Task<string>> generate)
    {
        GenerateButton.IsEnabled = true;
        StackPanel panel = new() { Spacing = 10, Width = 280 };
        panel.Children.Add(new TextBlock { Text = AppText.Get("DescribeTheFormula_3044764"), FontSize = 16 });
        TextBox prompt = new() { PlaceholderText = AppText.Get("ForExampleTheQuadraticFormula_bb843a4"), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 100, MaxLength = 4000 }; panel.Children.Add(prompt);
        TextBlock error = new() { TextWrapping = TextWrapping.Wrap };
        Button submit = new() { Content = AppText.Get("Generate_49e49bb"), HorizontalAlignment = HorizontalAlignment.Right, Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        Flyout flyout = new() { Content = panel }; GenerateButton.Flyout = flyout;
        panel.Children.Add(error); panel.Children.Add(submit);
        submit.Click += async (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(prompt.Text)) return;
            submit.IsEnabled = false; error.Text = AppText.Get("Generating_d20a447");
            try { string formula = await generate(prompt.Text, lifetime.Token); if (!closed) { SourceBox.Text = formula; flyout.Hide(); } }
            catch (OperationCanceledException) { }
            catch (Exception exception) { if (!closed) error.Text = exception.Message; }
            finally { if (!closed) submit.IsEnabled = true; }
        };
    }
}
