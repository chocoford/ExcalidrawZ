using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.Media.Core;

namespace ExcalidrawZ.App.Views;

public sealed partial class TipDetailView : UserControl
{
    public TipDetailView(
        string title,
        string description,
        params TipDetailSection[] sections)
    {
        InitializeComponent();
        DetailTitle.Text = title;
        DetailDescription.Text = description;

        foreach (TipDetailSection section in sections)
        {
            StackPanel sectionPanel = new() { Spacing = 8 };
            if (!string.IsNullOrWhiteSpace(section.Title))
            {
                sectionPanel.Children.Add(new TextBlock
                {
                    Text = section.Title,
                    FontSize = 18,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap,
                });
            }

            sectionPanel.Children.Add(new TextBlock
            {
                Text = section.Body,
                Style = (Microsoft.UI.Xaml.Style)Application.Current.Resources["BodyTextBlockStyle"],
                TextWrapping = Microsoft.UI.Xaml.TextWrapping.WrapWholeWords,
            });

            if (section.DemoUri is not null)
            {
                Border videoFrame = new()
                {
                    Height = 300,
                    CornerRadius = new CornerRadius(8),
                    Background = new SolidColorBrush(Microsoft.UI.Colors.Black),
                    Child = new MediaPlayerElement
                    {
                        AreTransportControlsEnabled = true,
                        AutoPlay = false,
                        Source = MediaSource.CreateFromUri(section.DemoUri),
                        Stretch = Stretch.Uniform,
                    },
                };
                sectionPanel.Children.Add(videoFrame);
            }

            SectionsPanel.Children.Add(sectionPanel);
        }
    }
}

public sealed record TipDetailSection(
    string Title,
    string Body,
    Uri? DemoUri = null);
