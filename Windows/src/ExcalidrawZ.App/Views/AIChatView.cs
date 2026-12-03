using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace ExcalidrawZ.App.Views;

/// <summary>Native chat surface. Networking and document permissions belong to the window controller.</summary>
public sealed class AIChatView : UserControl
{
    private readonly StackPanel messages = new() { Spacing = 12, Padding = new Thickness(16) };
    private readonly ScrollViewer scroll;
    private readonly TextBox input = new() { PlaceholderText = "Ask, edit, generate…", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 76, MaxHeight = 180, MaxLength = 24000 };
    private readonly ComboBox model = new() { PlaceholderText = "Model", HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 120 };
    private readonly ComboBox history = new() { PlaceholderText = "Conversations", HorizontalAlignment = HorizontalAlignment.Stretch, DisplayMemberPath = "Title" };
    private readonly CheckBox agent = new() { Content = "Allow canvas edits" };
    private readonly CheckBox library = new() { Content = "Allow file access" };
    private readonly Button send = new() { Content = "Send" };
    private readonly Button stop = new() { Content = "Stop", Visibility = Visibility.Collapsed };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Opacity = .75 };
    private readonly TextBlock attachments = new() { TextWrapping = TextWrapping.Wrap, Opacity = .75 };
    private readonly Dictionary<string, TextBlock> messageBodies = new(StringComparer.Ordinal);
    private Grid? privacyShield;
    public event Action? UnlockRequested;
    public void SetPrivacyShield(bool visible)
    {
        if (privacyShield is null)
        {
            UIElement content = (UIElement)Content;
            Grid wrapper = new(); Content = wrapper; wrapper.Children.Add(content);
            privacyShield = new() { Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SolidBackgroundFillColorBaseBrush"] };
            StackPanel panel = new() { Spacing = 16, Margin = new Thickness(20), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            panel.Children.Add(new FontIcon { Glyph = "\uE72E", FontSize = 32 });
            panel.Children.Add(new TextBlock { Text = "This conversation is locked", TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center });
            Button unlock = new() { Content = "Unlock", HorizontalAlignment = HorizontalAlignment.Center, Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
            unlock.Click += (_, _) => UnlockRequested?.Invoke(); panel.Children.Add(unlock);
            Button create = new() { Content = "New conversation", HorizontalAlignment = HorizontalAlignment.Center }; create.Click += (_, _) => NewRequested?.Invoke(); panel.Children.Add(create);
            privacyShield.Children.Add(panel); wrapper.Children.Add(privacyShield);
        }
        privacyShield.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }
    public event Action? SendRequested;
    public event Action? StopRequested;
    public event Action? NewRequested;
    public event Action? AttachRequested;
    public event Action? SnapshotRequested;
    public event Action? RevertRequested;
    public event Action<string>? ConversationRequested;
    public event Action? DeleteRequested;
    public string Prompt => input.Text.Trim();
    public string? Model => model.SelectedItem as string;
    public bool AllowEdits => agent.IsChecked == true;
    public bool AllowFiles => library.IsChecked == true;
    public void ClearPrompt() => input.Text = "";
    public void SetStatus(string text) => status.Text = text;
    public void SetAttachments(int count) => attachments.Text = count == 0 ? "" : $"{count} image{(count == 1 ? "" : "s")} attached";
    public void SetModels(IEnumerable<string> models, string? selected)
    { string[] available = models.Distinct(StringComparer.Ordinal).ToArray(); model.ItemsSource = available; model.SelectedItem = available.Contains(selected) ? selected : available.FirstOrDefault(); }
    public void SetHistory(IEnumerable<ExcalidrawZ.Storage.AI.AiConversationSummary> items) => history.ItemsSource = items.ToArray();
    public void ResetMessages(JsonArray items)
    { messages.Children.Clear(); messageBodies.Clear(); foreach (var item in items.OfType<JsonObject>()) UpdateMessage(item); }
    public void UpdateMessage(JsonObject message)
    {
        string role = message["role"]?.GetValue<string>() ?? "assistant";
        string id = message["id"]?.GetValue<string>() ?? "stream";
        if (!messageBodies.TryGetValue(id, out TextBlock? body))
        {
            StackPanel card = new() { Spacing = 5 };
            card.Children.Add(new TextBlock { Text = role == "user" ? "You" : role == "tool" ? "Tool result" : "ExcalidrawZ", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Opacity = .8 });
            body = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
            card.Children.Add(body); messages.Children.Add(card); messageBodies[id] = body;
        }
        string text = message["content"]?.GetValue<string>() ?? "";
        if (role == "tool")
        {
            try { var result = JsonNode.Parse(text); text = result?["error"]?.GetValue<string>() ?? result?["message"]?.GetValue<string>() ?? "Completed"; }
            catch (System.Text.Json.JsonException) { text = "Completed"; }
        }
        if (message["toolCalls"] is JsonArray calls && calls.Count > 0)
            text += (text.Length > 0 ? "\n" : "") + string.Join(" · ", calls.Select(call => call?["name"]?.GetValue<string>()?.Replace('_', ' ')));
        if (text.Length == 0 && message["files"] is JsonArray images && images.Count > 0) text = $"{images.Count} attached image(s)";
        body.Text = text;
        DispatcherQueue.TryEnqueue(() => scroll.ChangeView(null, scroll.ScrollableHeight, null, true));
    }
    public void SetBusy(bool busy)
    {
        input.IsEnabled = model.IsEnabled = history.IsEnabled = agent.IsEnabled = library.IsEnabled = !busy;
        send.Visibility = busy ? Visibility.Collapsed : Visibility.Visible; stop.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
    }
    public AIChatView()
    {
        Grid root = new() { RowDefinitions = { new() { Height = GridLength.Auto }, new() { Height = new GridLength(1, GridUnitType.Star) }, new() { Height = GridLength.Auto } } };
        Grid heading = new() { Padding = new Thickness(12), ColumnSpacing = 8, ColumnDefinitions = { new() { Width = new GridLength(1, GridUnitType.Star) }, new() { Width = GridLength.Auto }, new() { Width = GridLength.Auto } } };
        heading.Children.Add(history); AddButton(heading, "New", 1, () => NewRequested?.Invoke()); AddButton(heading, "Delete", 2, () => DeleteRequested?.Invoke());
        history.SelectionChanged += (_, _) => { if (history.SelectedItem is ExcalidrawZ.Storage.AI.AiConversationSummary item) ConversationRequested?.Invoke(item.Id); };
        root.Children.Add(heading);
        scroll = new() { Content = messages, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }; Grid.SetRow(scroll, 1); root.Children.Add(scroll);
        StackPanel composer = new() { Spacing = 8, Padding = new Thickness(12) };
        composer.Children.Add(model); composer.Children.Add(agent); composer.Children.Add(library); composer.Children.Add(attachments); composer.Children.Add(input);
        input.KeyDown += (_, args) => { if (args.Key == VirtualKey.Enter && Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down)) { args.Handled = true; SendRequested?.Invoke(); } };
        Grid actions = new() { ColumnSpacing = 4, ColumnDefinitions = { new() { Width = GridLength.Auto }, new() { Width = GridLength.Auto }, new() { Width = GridLength.Auto }, new() { Width = new GridLength(1, GridUnitType.Star) } } };
        AddButton(actions, "Attach", 0, () => AttachRequested?.Invoke()); AddButton(actions, "Canvas", 1, () => SnapshotRequested?.Invoke()); AddButton(actions, "Revert", 2, () => RevertRequested?.Invoke());
        StackPanel submits = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        send.Style = (Style)Application.Current.Resources["AccentButtonStyle"]; send.Click += (_, _) => SendRequested?.Invoke(); stop.Click += (_, _) => StopRequested?.Invoke(); submits.Children.Add(send); submits.Children.Add(stop); Grid.SetColumn(submits, 3); actions.Children.Add(submits);
        composer.Children.Add(actions); composer.Children.Add(status); Grid.SetRow(composer, 2); root.Children.Add(composer); Content = root;
    }
    private static void AddButton(Grid grid, string title, int column, Action action)
    {
        object content = title switch { "Attach" => new FontIcon { Glyph = "\uE723", FontSize = 16 }, "Canvas" => new FontIcon { Glyph = "\uE722", FontSize = 16 }, "Revert" => new FontIcon { Glyph = "\uE7A7", FontSize = 16 }, _ => title };
        Button button = new() { Content = content, Padding = new Thickness(8, 5, 8, 5) }; ToolTipService.SetToolTip(button, title);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, title);
        button.Click += (_, _) => action(); Grid.SetColumn(button, column); grid.Children.Add(button);
    }
}
