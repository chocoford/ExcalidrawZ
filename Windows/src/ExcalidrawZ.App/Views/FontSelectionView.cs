using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;

namespace ExcalidrawZ.App.Views;

public sealed class FontSelectionView : StackPanel
{
    private readonly TextBox search = new() { PlaceholderText = AppText.Get("Search") };
    private readonly SettingsSegmentedControl filter = new("Font categories", ["All", "Selected"]);
    private readonly ListView list = new() { SelectionMode = ListViewSelectionMode.None, IsItemClickEnabled = true, Height = 300 };
    private readonly FontSelectionItem[] items;
    private readonly HashSet<string> available;
    private readonly Button done = new() { Content = AppText.Get("Done_11a6767"), MinWidth = 80, Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
    private readonly InfoBar error = new() { IsOpen = false, Severity = InfoBarSeverity.Error, Visibility = Visibility.Collapsed };
    public event Action? CancelRequested;
    public event Action? DoneRequested;
    public IReadOnlyList<string> SelectedFonts => items.Where(item => item.IsSelected).Select(item => item.Name).ToArray();

    public FontSelectionView(IEnumerable<string> installed, IEnumerable<string> selected)
    {
        Spacing = 12;
        var chosen = selected.ToHashSet(StringComparer.OrdinalIgnoreCase);
        available = installed.ToHashSet(StringComparer.OrdinalIgnoreCase);
        items = available.Concat(chosen).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).Select(name => new FontSelectionItem(name, chosen.Contains(name))).ToArray();
        Grid header = new() { ColumnDefinitions = { new() { Width = new(1, GridUnitType.Star) }, new() { Width = GridLength.Auto } } };
        header.Children.Add(new TextBlock { Text = AppText.Get("SelectFonts_89beca0"), FontSize = 18, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        Button close = new() { Content = new FontIcon { Glyph = "\uE711", FontSize = 12 }, Style = (Style)Application.Current.Resources["SubtleButtonStyle"] };
        AutomationProperties.SetName(close, AppText.Get("Close")); close.Click += (_, _) => CancelRequested?.Invoke(); Grid.SetColumn(close, 1); header.Children.Add(close); Children.Add(header);
        Children.Add(search); Children.Add(filter);
        list.ItemTemplate = (DataTemplate)XamlReader.Load("""
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
              <Grid ColumnDefinitions="*,Auto" Padding="12,4" ColumnSpacing="12">
                <TextBlock Text="{Binding Name}" FontFamily="{Binding Family}" FontSize="16" TextTrimming="CharacterEllipsis" />
                <FontIcon Grid.Column="1" Glyph="&#xE73E;" FontSize="14" Foreground="{ThemeResource AccentTextFillColorPrimaryBrush}" Visibility="{Binding SelectedVisibility}" />
              </Grid>
            </DataTemplate>
            """);
        list.ItemClick += (_, args) => { if (args.ClickedItem is FontSelectionItem item) { item.IsSelected = !item.IsSelected; if (filter.SelectedIndex == 1) Refresh(); } };
        search.TextChanged += (_, _) => Refresh(); filter.SelectionChanged += _ => Refresh(); Children.Add(list);
        StackPanel footer = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        Button cancel = new() { Content = AppText.Get("Cancel"), MinWidth = 80 }; cancel.Click += (_, _) => CancelRequested?.Invoke();
        done.Click += (_, _) => DoneRequested?.Invoke(); footer.Children.Add(cancel); footer.Children.Add(done); Children.Add(error); Children.Add(footer);
        Refresh();
    }
    private void Refresh() => list.ItemsSource = items.Where(item => (filter.SelectedIndex == 0 ? available.Contains(item.Name) : item.IsSelected) && item.Name.Contains(search.Text.Trim(), StringComparison.CurrentCultureIgnoreCase)).ToArray();
    public void SetBusy(bool busy) { done.IsEnabled = !busy; list.IsEnabled = !busy; search.IsEnabled = !busy; filter.IsEnabled = !busy; }
    public void ShowError(string message) { error.Message = message; error.IsOpen = true; error.Visibility = Visibility.Visible; }
}

[Microsoft.UI.Xaml.Data.Bindable]
public sealed class FontSelectionItem(string name, bool selected) : ObservableObject
{
    private bool isSelected = selected;
    public string Name => name;
    public FontFamily Family { get; } = new(name);
    public Visibility SelectedVisibility => isSelected ? Visibility.Visible : Visibility.Collapsed;
    public bool IsSelected { get => isSelected; set { if (SetProperty(ref isSelected, value)) OnPropertyChanged(nameof(SelectedVisibility)); } }
}
