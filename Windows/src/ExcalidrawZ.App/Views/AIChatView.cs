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
    private readonly TextBox input = new() { PlaceholderText = AppText.Get("AskEditGenerate_e5e66ad"), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 76, MaxHeight = 180, MaxLength = 24000 };
    private readonly ComboBox model = new() { PlaceholderText = AppText.Get("Model_5e2c614"), HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 120 };
    private readonly Button byokModel = new() { HorizontalAlignment = HorizontalAlignment.Stretch, Visibility = Visibility.Collapsed };
    private readonly ComboBox history = new() { PlaceholderText = AppText.Get("Conversations_1d432f5"), HorizontalAlignment = HorizontalAlignment.Stretch, DisplayMemberPath = "Title" };
    private readonly CheckBox agent = new() { Content = AppText.Get("AllowCanvasEdits_d89866b") };
    private readonly CheckBox library = new() { Content = AppText.Get("AllowFileAccess_f7ff9f5") };
    private readonly Button send = new() { Content = AppText.Get("Send_f6f4688") };
    private readonly Button stop = new() { Content = AppText.Get("Stop_cae7d57"), Visibility = Visibility.Collapsed };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Opacity = .75 };
    private readonly TextBlock attachments = new() { TextWrapping = TextWrapping.Wrap, Opacity = .75 };
    private readonly Button attachButton;
    private readonly Button snapshotButton;
    private readonly Button clearAttachments = new() { Content = AppText.Get("Clear_83b12c2"), Visibility = Visibility.Collapsed };
    private bool busy, supportsImages;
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
            panel.Children.Add(new TextBlock { Text = AppText.Get("ThisConversationIsLocked_8ccb096"), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center });
            Button unlock = new() { Content = AppText.Get("Unlock_4ac709a"), HorizontalAlignment = HorizontalAlignment.Center, Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
            unlock.Click += (_, _) => UnlockRequested?.Invoke(); panel.Children.Add(unlock);
            Button create = new() { Content = AppText.Get("NewConversation_396c946"), HorizontalAlignment = HorizontalAlignment.Center }; create.Click += (_, _) => NewRequested?.Invoke(); panel.Children.Add(create);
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
    public event Action? ModelChanged;
    public event Action? ByokModelRequested;
    public event Action? ClearAttachmentsRequested;
    public event Action<JsonObject, bool>? ProposalRequested;
    public event Action<string>? ConversationRequested;
    public event Action? DeleteRequested;
    public string Prompt => input.Text.Trim();
    public string? Model => (model.SelectedItem as ModelOption)?.Id;
    public sealed record ModelOption(string Id, string Name);
    public bool AllowEdits => agent.IsChecked == true;
    public bool AllowFiles => library.IsChecked == true;
    public void ClearPrompt() => input.Text = "";
    public void SetStatus(string text) => status.Text = text;
    public void SetAttachments(int count)
    {
        attachments.Text = count == 0 ? "" : AppText.Format("AttachedImageCount", count);
        clearAttachments.Visibility = count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }
    public void SetImageCapability(bool supported)
    {
        supportsImages = supported;
        attachButton.IsEnabled = snapshotButton.IsEnabled = supported && !busy;
    }
    public void SetModels(IEnumerable<string> models, string? selected)
        => SetModelOptions(models.Select(id => new ModelOption(id, id)), selected);

    public void UseByokModelPicker(bool enabled)
    {
        model.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
        byokModel.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        byokModel.Content = new TextBlock { Text = Model ?? AppText.Get("ByokChooseModel"), TextTrimming = TextTrimming.CharacterEllipsis };
    }

    public void SetModelOptions(IEnumerable<ModelOption> models, string? selected, bool selectFirst = true)
    {
        var available = models.DistinctBy(option => option.Id).ToArray();
        model.DisplayMemberPath = nameof(ModelOption.Name);
        model.ItemsSource = available;
        model.SelectedItem = available.FirstOrDefault(option => option.Id == selected) ?? (selectFirst ? available.FirstOrDefault() : null);
    }
    public void SetHistory(IEnumerable<ExcalidrawZ.Storage.AI.AiConversationSummary> items) => history.ItemsSource = items.ToArray();
    public void ResetMessages(JsonArray items)
    { messages.Children.Clear(); messageBodies.Clear(); foreach (var item in items.OfType<JsonObject>().Where(ExcalidrawZ.Storage.AI.AiConversationContext.IsActive)) UpdateMessage(item); }
    public void UpdateMessage(JsonObject message)
    {
        string role = message["role"]?.GetValue<string>() ?? "assistant";
        string id = message["id"]?.GetValue<string>() ?? "stream";
        if (!messageBodies.TryGetValue(id, out TextBlock? body))
        {
            StackPanel card = new() { Spacing = 5 };
            card.Children.Add(new TextBlock { Text = role == "user" ? AppText.Get("You_08b0419") : role == "tool" ? AppText.Get("ToolResult_9bb620e") : "ExcalidrawZ", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Opacity = .8 });
            body = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
            card.Children.Add(body); messages.Children.Add(card); messageBodies[id] = body;
        }
        string text = message["content"]?.GetValue<string>() ?? "";
        if (role == "tool")
        {
            try { var result = JsonNode.Parse(text); text = result?["error"]?.GetValue<string>() ?? result?["message"]?.GetValue<string>() ?? AppText.Get("Done_11a6767"); }
            catch (System.Text.Json.JsonException) { text = AppText.Get("Done_11a6767"); }
        }
        if (message["toolCalls"] is JsonArray calls && calls.Count > 0)
            text += (text.Length > 0 ? "\n" : "") + string.Join(" · ", calls.Select(call => call?["name"]?.GetValue<string>()?.Replace('_', ' ')));
        if (text.Length == 0 && message["files"] is JsonArray images && images.Count > 0) text = $"{images.Count} attached image(s)";
        body.Text = text;
        if (message["proposal"] is JsonObject artifact && body.Parent is StackPanel { Children.Count: 2 } proposalCard)
        {
            StackPanel actions = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
            Button preview = new() { Content = AppText.Get("AiProposalTitle") };
            preview.Click += (_, _) => ProposalRequested?.Invoke(artifact, false);
            Button apply = new() { Content = AppText.Get("AiProposalApply") };
            apply.Click += (_, _) => ProposalRequested?.Invoke(artifact, true);
            actions.Children.Add(preview); actions.Children.Add(apply); proposalCard.Children.Add(actions);
        }
        DispatcherQueue.TryEnqueue(() => scroll.ChangeView(null, scroll.ScrollableHeight, null, true));
    }
    public void SetBusy(bool busy)
    {
        this.busy = busy;
        input.IsEnabled = model.IsEnabled = byokModel.IsEnabled = history.IsEnabled = agent.IsEnabled = library.IsEnabled = !busy;
        clearAttachments.IsEnabled = !busy;
        SetImageCapability(supportsImages);
        send.Visibility = busy ? Visibility.Collapsed : Visibility.Visible; stop.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
    }
    public AIChatView()
    {
        Grid root = new() { RowDefinitions = { new() { Height = GridLength.Auto }, new() { Height = new GridLength(1, GridUnitType.Star) }, new() { Height = GridLength.Auto } } };
        Grid heading = new() { Padding = new Thickness(12), ColumnSpacing = 8, ColumnDefinitions = { new() { Width = new GridLength(1, GridUnitType.Star) }, new() { Width = GridLength.Auto }, new() { Width = GridLength.Auto } } };
        heading.Children.Add(history);
        AddButton(heading, AppText.Get("AIChatNew"), 1, () => NewRequested?.Invoke());
        AddButton(heading, AppText.Get("Delete_e2d0a54"), 2, () => DeleteRequested?.Invoke());
        history.SelectionChanged += (_, _) => { if (history.SelectedItem is ExcalidrawZ.Storage.AI.AiConversationSummary item) ConversationRequested?.Invoke(item.Id); };
        root.Children.Add(heading);
        scroll = new() { Content = messages, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }; Grid.SetRow(scroll, 1); root.Children.Add(scroll);
        StackPanel composer = new() { Spacing = 8, Padding = new Thickness(12) };
        composer.Children.Add(model); composer.Children.Add(byokModel); composer.Children.Add(agent); composer.Children.Add(library);
        byokModel.Click += (_, _) => ByokModelRequested?.Invoke();
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(byokModel, AppText.Get("ByokChooseModel"));
        StackPanel imageStatus = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
        clearAttachments.Click += (_, _) => ClearAttachmentsRequested?.Invoke();
        imageStatus.Children.Add(attachments); imageStatus.Children.Add(clearAttachments); composer.Children.Add(imageStatus); composer.Children.Add(input);
        input.KeyDown += (_, args) => { if (args.Key == VirtualKey.Enter && Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down)) { args.Handled = true; SendRequested?.Invoke(); } };
        Grid actions = new() { ColumnSpacing = 4, ColumnDefinitions = { new() { Width = GridLength.Auto }, new() { Width = GridLength.Auto }, new() { Width = GridLength.Auto }, new() { Width = new GridLength(1, GridUnitType.Star) } } };
        attachButton = AddButton(actions, AppText.Get("AttachImage_2eacc5e"), 0, () => AttachRequested?.Invoke(), "\uE723");
        snapshotButton = AddButton(actions, AppText.Get("AttachCanvas_a67546c"), 1, () => SnapshotRequested?.Invoke(), "\uE722");
        model.SelectionChanged += (_, _) => ModelChanged?.Invoke();
        SetImageCapability(false);
        AddButton(actions, AppText.Get("AIChatRevert"), 2, () => RevertRequested?.Invoke(), "\uE7A7");
        StackPanel submits = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        send.Style = (Style)Application.Current.Resources["AccentButtonStyle"]; send.Click += (_, _) => SendRequested?.Invoke(); stop.Click += (_, _) => StopRequested?.Invoke(); submits.Children.Add(send); submits.Children.Add(stop); Grid.SetColumn(submits, 3); actions.Children.Add(submits);
        composer.Children.Add(actions); composer.Children.Add(status); Grid.SetRow(composer, 2); root.Children.Add(composer); Content = root;
    }
    private static Button AddButton(Grid grid, string title, int column, Action action, string? glyph = null)
    {
        object content = glyph is null ? title : new FontIcon { Glyph = glyph, FontSize = 16 };
        Button button = new() { Content = content, Padding = new Thickness(8, 5, 8, 5) }; ToolTipService.SetToolTip(button, title);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, title);
        button.Click += (_, _) => action(); Grid.SetColumn(button, column); grid.Children.Add(button);
        return button;
    }
}
