using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace ExcalidrawZ.App.Views;

public sealed class PresentationOverviewSlide(int index, int number, string title, BitmapImage image)
{
    public int Index { get; } = index;
    public int Number { get; } = number;
    public string Title { get; } = title;
    public BitmapImage Image { get; } = image;
}

public sealed partial class PresentationOverview : UserControl
{
    public event EventHandler<int>? SlideChosen;
    public event EventHandler? CloseRequested;

    public PresentationOverview() => InitializeComponent();
    public void SetSlides(IReadOnlyList<PresentationOverviewSlide> slides) => SlidesGrid.ItemsSource = slides;
    public void SelectSlide(int index)
    {
        SlidesGrid.SelectedIndex = index;
        if (SlidesGrid.SelectedItem is { } selected) SlidesGrid.ScrollIntoView(selected);
    }
    public void FocusSlides()
    {
        if (SlidesGrid.ContainerFromIndex(SlidesGrid.SelectedIndex) is Control container) container.Focus(FocusState.Programmatic);
        else SlidesGrid.Focus(FocusState.Programmatic);
    }
    public bool TryActivateSelection()
    {
        if (XamlRoot is null || FocusManager.GetFocusedElement(XamlRoot) is not DependencyObject focused ||
            SlidesGrid.SelectedItem is not PresentationOverviewSlide selected) return false;
        for (DependencyObject? current = focused; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (!ReferenceEquals(current, SlidesGrid)) continue;
            SlideChosen?.Invoke(this, selected.Index); return true;
        }
        return false;
    }
    private void SlidesGrid_ItemClick(object sender, ItemClickEventArgs args)
    {
        if (args.ClickedItem is PresentationOverviewSlide slide) SlideChosen?.Invoke(this, slide.Index);
    }
    private void CloseButton_Click(object sender, RoutedEventArgs args) => CloseRequested?.Invoke(this, EventArgs.Empty);
}
