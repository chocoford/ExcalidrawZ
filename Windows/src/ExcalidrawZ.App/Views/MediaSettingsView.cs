using CommunityToolkit.Mvvm.ComponentModel;
using ExcalidrawZ.Storage.Documents;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;

namespace ExcalidrawZ.App.Views;

public sealed class MediaSettingsView : Grid
{
    private readonly GridView gallery = new() { SelectionMode = ListViewSelectionMode.Single, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly StackPanel inspector = new() { Spacing = 12, Margin = new(12, 0, 0, 0) };
    private readonly TextBlock empty = SettingsFormLayout.Text(AppText.Get("NoEmbeddedImagesFound_76ad4d1"));
    private readonly Grid workspace = new() { ColumnSpacing = 12, RowSpacing = 12 };
    public event Action? CleanupRequested;
    public event Action? RefreshRequested;
    public event Action<EmbeddedMediaItem>? SaveRequested;
    public event Action<string>? OpenDrawingRequested;

    public MediaSettingsView()
    {
        RowSpacing = 12; RowDefinitions.Add(new() { Height = GridLength.Auto }); RowDefinitions.Add(new() { Height = GridLength.Auto });
        workspace.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) }); workspace.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        workspace.RowDefinitions.Add(new() { Height = GridLength.Auto }); workspace.RowDefinitions.Add(new() { Height = GridLength.Auto });
        gallery.MinHeight = 360; gallery.MaxHeight = 520;
        gallery.Padding = new(16, 16, 16, 12);
        gallery.ItemsPanel = (ItemsPanelTemplate)XamlReader.Load("<ItemsPanelTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><ItemsWrapGrid Orientation='Horizontal' ItemWidth='160' ItemHeight='168'/></ItemsPanelTemplate>");
        gallery.ItemTemplate = (DataTemplate)XamlReader.Load("""
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
              <Grid RowDefinitions="128,Auto" Padding="6">
                <Image Source="{Binding Image}" Stretch="Uniform" />
                <TextBlock Grid.Row="1" Text="{Binding Caption}" FontSize="11" Foreground="{ThemeResource TextFillColorSecondaryBrush}" TextTrimming="CharacterEllipsis" Margin="0,6,0,0" />
              </Grid>
            </DataTemplate>
            """);
        gallery.ItemContainerStyle = new Style(typeof(GridViewItem)) { Setters = { new Setter(Control.PaddingProperty, new Thickness(0)), new Setter(Control.MarginProperty, new Thickness(4)), new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch) } };
        gallery.SelectionChanged += (_, _) => ShowDetails(gallery.SelectedItem as MediaSettingsItem); AutomationProperties.SetName(gallery, AppText.Get("MediaGallery_985075e"));
        workspace.Children.Add(gallery); empty.HorizontalAlignment = HorizontalAlignment.Center; empty.VerticalAlignment = VerticalAlignment.Center; empty.FontSize = 18; workspace.Children.Add(empty);
        Grid.SetColumn(inspector, 1); workspace.Children.Add(inspector); Children.Add(workspace);
        StackPanel actions = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
        Button cleanup = new() { Content = AppText.Get("CleanUp_650917c"), CornerRadius = new(16) }; cleanup.Click += (_, _) => CleanupRequested?.Invoke(); actions.Children.Add(cleanup);
        Button refresh = new() { Content = AppText.Get("Refresh_0e91610") }; refresh.Click += (_, _) => RefreshRequested?.Invoke(); actions.Children.Add(refresh); Grid.SetRow(actions, 1); Children.Add(actions);
        workspace.SizeChanged += (_, args) =>
        {
            bool narrow = args.NewSize.Width < 700;
            Grid.SetColumn(inspector, narrow ? 0 : 1); Grid.SetRow(inspector, narrow ? 1 : 0); inspector.Width = narrow ? double.NaN : 320; inspector.Margin = narrow ? new(0, 12, 0, 0) : new(12, 0, 0, 0);
        };
        gallery.SizeChanged += (_, args) => { if (gallery.ItemsPanelRoot is ItemsWrapGrid wrap) { double available = Math.Max(150, args.NewSize.Width - 32); int columns = Math.Max(1, (int)((available + 8) / 158)); wrap.ItemWidth = Math.Min(220, Math.Max(150, available / columns)); } };
        SetItems([]);
    }
    public void SetItems(IReadOnlyList<MediaSettingsItem> items)
    { string? selected = (gallery.SelectedItem as MediaSettingsItem)?.Item.Id; gallery.ItemsSource = items; gallery.SelectedItem = items.FirstOrDefault(item => item.Item.Id == selected); empty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed; }
    private void ShowDetails(MediaSettingsItem? entry)
    {
        inspector.Children.Clear(); inspector.Visibility = entry is null ? Visibility.Collapsed : Visibility.Visible; if (entry is null) return;
        Grid header = new() { ColumnDefinitions = { new() { Width = new(1, GridUnitType.Star) }, new() { Width = GridLength.Auto } } };
        header.Children.Add(SettingsFormLayout.Text(entry.Caption, "SettingsSectionHeaderStyle"));
        Button close = new() { Content = new FontIcon { Glyph = "\uE711", FontSize = 12 }, Style = (Style)Application.Current.Resources["SubtleButtonStyle"] };
        AutomationProperties.SetName(close, AppText.Get("CloseMediaDetails_1e5088f")); close.Click += (_, _) => gallery.SelectedItem = null; Grid.SetColumn(close, 1); header.Children.Add(close); inspector.Children.Add(header);
        inspector.Children.Add(new Image { Source = entry.Image, Height = 180, Stretch = Stretch.Uniform });
        inspector.Children.Add(new SettingsFormGroup(SettingsFormLayout.Row(AppText.Get("Type_baaddf7"), entry.Item.MimeType), SettingsFormLayout.Row(AppText.Get("Size_1af8519"), AppText.Format("KB_111056c", entry.Item.Data.LongLength / 1024d))));
        Button save = new() { Content = AppText.Get("SaveImage_3867f27"), HorizontalAlignment = HorizontalAlignment.Left }; save.Click += (_, _) => SaveRequested?.Invoke(entry.Item); inspector.Children.Add(save);
        inspector.Children.Add(SettingsFormLayout.Text(AppText.Get("Drawings_e4469f5"), "SettingsSectionHeaderStyle"));
        foreach (string path in entry.Item.References.Select(reference => reference.DrawingPath).Distinct(StringComparer.OrdinalIgnoreCase))
        { Button open = new() { Content = Path.GetFileNameWithoutExtension(path), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left }; open.Click += (_, _) => OpenDrawingRequested?.Invoke(path); inspector.Children.Add(open); }
    }
}

[Microsoft.UI.Xaml.Data.Bindable]
public sealed class MediaSettingsItem(EmbeddedMediaItem item, ImageSource? image) : ObservableObject
{
    public EmbeddedMediaItem Item => item;
    public ImageSource? Image => image;
    public string Caption => item.References.Count > 0 ? Path.GetFileNameWithoutExtension(item.References[0].DrawingPath) : item.MimeType;
}
