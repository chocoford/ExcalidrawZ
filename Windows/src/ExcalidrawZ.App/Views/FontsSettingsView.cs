using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace ExcalidrawZ.App.Views;

public sealed class FontsSettingsView : UserControl
{
    private readonly StackPanel body = new() { Spacing = 8 };
    private readonly ListView fonts = new() { SelectionMode = ListViewSelectionMode.Extended, MaxHeight = 420 };
    private readonly Grid fontContent = new();
    private readonly TextBlock empty = SettingsFormLayout.Text(AppText.Get("AddYourCustomFontsHere_7aa766d"));
    private readonly Button remove = new() { Content = new FontIcon { Glyph = "\uE738", FontSize = 14 }, IsEnabled = false, Style = (Style)Application.Current.Resources["SubtleButtonStyle"], Width = 32, Height = 32, MinWidth = 0, Padding = new(0) };
    private readonly InfoBar error = new() { IsOpen = false, Severity = InfoBarSeverity.Error, Visibility = Visibility.Collapsed };
    private readonly IReadOnlyList<string> installed;
    private readonly Func<IReadOnlyList<string>, Task> save;
    private string[] added;
    public IReadOnlyList<string> AddedFonts => added;

    public FontsSettingsView(IReadOnlyList<string> installed, IEnumerable<string> added, Func<IReadOnlyList<string>, Task> save, Func<Task> openSystemFonts)
    {
        this.installed = installed; this.added = Normalize(added); this.save = save; Content = body;
        body.Children.Add(SettingsFormLayout.Text(AppText.Get("AddedFonts_c3176c3"), "SettingsSectionHeaderStyle"));
        empty.FontSize = 22; empty.FontWeight = Microsoft.UI.Text.FontWeights.Bold; empty.HorizontalAlignment = HorizontalAlignment.Center; empty.VerticalAlignment = VerticalAlignment.Center;
        fontContent.Children.Add(fonts); fontContent.Children.Add(empty);
        body.Children.Add(new SettingsFormGroup(fontContent));
        fonts.ItemContainerStyle = new Style(typeof(ListViewItem)) { Setters = { new Setter(Control.MinHeightProperty, 28d), new Setter(Control.PaddingProperty, new Thickness(12, 4, 12, 4)), new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch) } };
        AutomationProperties.SetName(fonts, AppText.Get("AddedFonts_c3176c3")); fonts.SelectionChanged += (_, _) => remove.IsEnabled = fonts.SelectedItems.Count > 0;
        fonts.KeyDown += async (_, args) => { if (args.Key is VirtualKey.Delete or VirtualKey.Back) { args.Handled = true; await RemoveAsync(); } };
        Grid footer = new() { ColumnDefinitions = { new() { Width = new(1, GridUnitType.Star) }, new() { Width = GridLength.Auto } }, Margin = new(0, 4, 0, 0) };
        Button system = new() { Content = AppText.Get("OpenWindowsFontSettings_341bc40"), HorizontalAlignment = HorizontalAlignment.Left };
        system.Click += async (_, _) => await RunAsync(openSystemFonts); footer.Children.Add(system);
        StackPanel actions = new() { Orientation = Orientation.Horizontal, Spacing = 4 }; Grid.SetColumn(actions, 1); footer.Children.Add(actions);
        remove.Click += async (_, _) => await RemoveAsync(); AutomationProperties.SetName(remove, AppText.Get("RemoveSelectedFonts_9b3b2b8")); actions.Children.Add(remove);
        Button add = new() { Content = new FontIcon { Glyph = "\uE710", FontSize = 14 }, Style = (Style)Application.Current.Resources["SubtleButtonStyle"], Width = 32, Height = 32, MinWidth = 0, Padding = new(0) }; AutomationProperties.SetName(add, AppText.Get("AddFonts_420422d"));
        add.Click += async (_, _) => await ShowPickerAsync(); actions.Children.Add(add); body.Children.Add(footer); body.Children.Add(error);
        Refresh();
    }
    private static string[] Normalize(IEnumerable<string> values) => values.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
    private void Refresh()
    {
        fonts.Items.Clear();
        foreach (string name in added) fonts.Items.Add(new TextBlock { Text = name, Tag = name, FontFamily = new FontFamily(name), FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis });
        empty.Visibility = added.Length == 0 ? Visibility.Visible : Visibility.Collapsed; fonts.Visibility = added.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        fontContent.MinHeight = added.Length == 0 ? 200 : 0;
        remove.IsEnabled = false;
    }
    private Task RemoveAsync()
    {
        var selected = fonts.SelectedItems.OfType<TextBlock>().Select(item => item.Text).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return selected.Count == 0 ? Task.CompletedTask : RunAsync(async () => { string[] next = added.Where(name => !selected.Contains(name)).ToArray(); await save(next); added = next; Refresh(); });
    }
    private async Task RunAsync(Func<Task> action)
    {
        error.Visibility = Visibility.Collapsed; IsEnabled = false;
        try { await action(); }
        catch (Exception exception) { error.Message = exception.Message; error.IsOpen = true; error.Visibility = Visibility.Visible; }
        finally { IsEnabled = true; }
    }
    private async Task ShowPickerAsync()
    {
        ContentDialog dialog = new() { XamlRoot = XamlRoot, RequestedTheme = ActualTheme };
        dialog.Resources["ContentDialogMaxWidth"] = 648d;
        FontSelectionView picker = new(installed, added) { Width = Math.Max(232, Math.Min(600, XamlRoot.Size.Width - 112)) };
        picker.CancelRequested += () => dialog.Hide();
        picker.DoneRequested += async () =>
        {
            picker.SetBusy(true);
            try { string[] next = Normalize(picker.SelectedFonts); await save(next); added = next; Refresh(); dialog.Hide(); }
            catch (Exception exception) { picker.ShowError(exception.Message); }
            finally { picker.SetBusy(false); }
        };
        var root = XamlRoot;
        void Resize(XamlRoot _, XamlRootChangedEventArgs __) => picker.Width = Math.Max(232, Math.Min(600, root.Size.Width - 112));
        root.Changed += Resize;
        dialog.Content = picker;
        try { await dialog.ShowAsync(); } finally { root.Changed -= Resize; }
    }
}
