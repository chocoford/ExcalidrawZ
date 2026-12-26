using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.System;

namespace ExcalidrawZ.App.Views;

// Capsule geometry is shared with AISettingsView+Tabs.swift.
public sealed class SettingsSegmentedControl : UserControl
{
    private readonly StackPanel segments = new() { Orientation = Orientation.Horizontal, Spacing = 2 };
    private int selectedIndex;
    private bool updating;
    public event Action<int>? SelectionChanged;
    public int SelectedIndex
    {
        get => selectedIndex;
        set
        {
            if (value < 0 || value >= segments.Children.Count || selectedIndex == value) return;
            selectedIndex = value; UpdateSelection(); SelectionChanged?.Invoke(value);
        }
    }
    public SettingsSegmentedControl(string name, IReadOnlyList<string> labels, int selected = 0, double segmentWidth = 72, double segmentHeight = 26)
    {
        HorizontalAlignment = HorizontalAlignment.Left;
        AutomationProperties.SetName(this, name); selectedIndex = selected;
        Content = new Border { Style = (Style)Application.Current.Resources["SettingsSegmentedTrackStyle"], Child = segments };
        for (int index = 0; index < labels.Count; index++)
        {
            int item = index;
            ToggleButton button = new() { Content = labels[index], Style = (Style)Application.Current.Resources["SettingsSegmentStyle"], Width = segmentWidth, Height = segmentHeight };
            AutomationProperties.SetName(button, labels[index]);
            button.Checked += (_, _) => { if (!updating) SelectedIndex = item; };
            button.Unchecked += (_, _) => { if (!updating && selectedIndex == item) button.IsChecked = true; };
            button.KeyDown += (_, args) =>
            {
                if (args.Key is not (VirtualKey.Left or VirtualKey.Right or VirtualKey.Home or VirtualKey.End)) return;
                int next = args.Key switch
                {
                    VirtualKey.Home => 0, VirtualKey.End => segments.Children.Count - 1,
                    VirtualKey.Left => (selectedIndex + segments.Children.Count - 1) % segments.Children.Count,
                    _ => (selectedIndex + 1) % segments.Children.Count,
                };
                ((ToggleButton)segments.Children[next]).Focus(FocusState.Keyboard);
                SelectedIndex = next; args.Handled = true;
            };
            segments.Children.Add(button);
        }
        UpdateSelection();
        SizeChanged += (_, args) =>
        {
            double width = Math.Min(segmentWidth, Math.Max(40, (args.NewSize.Width - 6 - (labels.Count - 1) * 2) / labels.Count));
            foreach (ToggleButton button in segments.Children) button.Width = width;
        };
    }
    internal bool ContainsKeyboardFocus => segments.Children.OfType<ToggleButton>().Any(button => button.FocusState == FocusState.Keyboard);
    internal void FocusSelectedWhenLoaded()
    {
        if (IsLoaded) { ((ToggleButton)segments.Children[selectedIndex]).Focus(FocusState.Keyboard); return; }
        RoutedEventHandler? loaded = null;
        loaded = (_, _) => { Loaded -= loaded; ((ToggleButton)segments.Children[selectedIndex]).Focus(FocusState.Keyboard); };
        Loaded += loaded;
    }
    private void UpdateSelection()
    {
        updating = true;
        for (int index = 0; index < segments.Children.Count; index++)
        {
            var button = (ToggleButton)segments.Children[index]; button.IsChecked = index == selectedIndex; button.IsTabStop = index == selectedIndex;
        }
        updating = false;
    }
}
