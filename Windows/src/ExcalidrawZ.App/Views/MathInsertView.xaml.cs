using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;

namespace ExcalidrawZ.App.Views;

public sealed partial class MathInsertView : UserControl, IAsyncDisposable
{
    private sealed class Curve(string expression, string color)
    {
        public string Expression = expression;
        public string Color = color;
    }
    private readonly Func<JsonObject, CancellationToken, Task> insert;
    private readonly CancellationTokenSource lifetime = new();
    private readonly List<Task> previewTasks = [];
    private readonly List<Curve> curves = [new("y = x", MathInputLibrary.FunctionColors[0])];
    private readonly Dictionary<string, string> plotSettings = new()
    {
        ["xMin"] = "-10", ["xMax"] = "10", ["yMin"] = "-10", ["yMax"] = "10", ["xLabel"] = "x", ["yLabel"] = "y",
    };
    private readonly DispatcherQueueTimer debounce;
    private readonly string previewBackground;
    private readonly bool dark;
    private CancellationTokenSource? previewCancellation;
    private JsonObject? renderedMath;
    private Task? insertionTask;
    private long revision;
    private bool initialized, closed, compact, functionWorkspace, buildingTools;
    private bool showGrid = true, canRetry = true;
    private string formulaColor = "#1e1e1e";
    private string? plotBackground;

    public MathInsertView(string background, bool dark, Func<JsonObject, CancellationToken, Task> insert)
    {
        this.insert = insert;
        previewBackground = background;
        this.dark = dark;
        InitializeComponent();
        PreviewPanel.Background = Brush(dark ? "#202020" : background);
        PreviewStatus.Foreground = Brush(dark ? "#cccccc" : "#666666");
        debounce = DispatcherQueue.CreateTimer();
        debounce.Interval = TimeSpan.FromMilliseconds(350);
        debounce.IsRepeating = false;
        debounce.Tick += Debounce_Tick;
        BuildFormulaColors();
        BuildFunctionRows();
        SetToolModes();
        initialized = true;
    }

    public event EventHandler? CloseRequested;
    public bool IsInserting { get; private set; }
    public void FocusEditor() => SourceBox.Focus(FocusState.Keyboard);
    public void Cancel()
    {
        debounce.Stop();
        if (!lifetime.IsCancellationRequested) lifetime.Cancel();
        previewCancellation?.Cancel();
    }
    public async ValueTask DisposeAsync()
    {
        if (closed) return;
        closed = true;
        Cancel();
        debounce.Tick -= Debounce_Tick;
        await Task.WhenAll(previewTasks);
        if (insertionTask is not null) await insertionTask;
        await CloseRendererAsync();
        lifetime.Dispose();
        GC.SuppressFinalize(this);
    }

    private JsonObject CreateRequest()
    {
        JsonObject request = new()
        {
            ["workspace"] = functionWorkspace ? "function" : "formula",
            ["previewBackground"] = dark ? "#202020" : previewBackground, ["dark"] = dark,
        };
        if (!functionWorkspace)
        {
            request["source"] = SourceBox.Text.Trim();
            request["color"] = formulaColor;
            return request;
        }
        JsonArray expressions = [];
        foreach (var curve in curves) expressions.Add(new JsonObject { ["expression"] = curve.Expression, ["colorHex"] = curve.Color });
        request["expressions"] = expressions;
        foreach (var (key, value) in plotSettings)
        {
            if (key.EndsWith("Label", StringComparison.Ordinal)) { request[key] = value.Trim(); continue; }
            if (!double.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out double number) || !double.IsFinite(number))
                throw new InvalidOperationException(AppText.Get("EnterAValidNumberFor_ba0f6f6"));
            request[key] = number;
        }
        request["showGrid"] = showGrid;
        request["backgroundColor"] = plotBackground;
        return request;
    }

    private void Source_Changed(object sender, TextChangedEventArgs args) => SchedulePreview();
    private void SchedulePreview(bool clearPreview = false)
    {
        if (!initialized || closed || IsInserting) return;
        revision++;
        renderedMath = null;
        debounce.Stop();
        previewCancellation?.Cancel();
        bool hasInput = functionWorkspace ? curves.Any(curve => !string.IsNullOrWhiteSpace(curve.Expression)) : !string.IsNullOrWhiteSpace(SourceBox.Text);
        // Keep the last completed image while typing; only the latest settled input is rendered.
        if (clearPreview || !hasInput) PreviewImage.Source = null;
        PreviewPlaceholder.Visibility = PreviewImage.Source is null ? Visibility.Visible : Visibility.Collapsed;
        PreviewStatus.Text = hasInput ? AppText.Get("PreviewUpdatesWhenYouPause_a449511")
            : functionWorkspace ? AppText.Get("EnterAFunctionToSee_24e1319") : AppText.Get("EnterLaTeXToSeeA_92b06d4");
        PreviewStatus.Foreground = Brush(dark ? "#cccccc" : "#666666");
        MessageBar.IsOpen = false;
        MessageBar.Visibility = Visibility.Collapsed;
        UpdateButtons();
        if (hasInput) debounce.Start();
    }
    private void Debounce_Tick(DispatcherQueueTimer sender, object args)
    {
        if (closed || lifetime.IsCancellationRequested) return;
        previewCancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        previewTasks.RemoveAll(task => task.IsCompleted);
        previewTasks.Add(RenderPreviewAsync(revision, previewCancellation));
    }
    private async Task RenderPreviewAsync(long version, CancellationTokenSource cancellation)
    {
        var token = cancellation.Token;
        try
        {
            var result = await RenderMathAsync(CreateRequest(), token);
            if (token.IsCancellationRequested || closed || version != revision) return;
            renderedMath = result.Math;
            // The PNG is rendered at 2x for sharpness; display at the SVG's logical size and only scale down to fit.
            PreviewImage.MaxWidth = result.Math["width"]!.GetValue<double>();
            PreviewImage.MaxHeight = result.Math["height"]!.GetValue<double>();
            PreviewImage.Source = result.Image;
            PreviewPlaceholder.Visibility = Visibility.Collapsed;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception exception)
        {
            if (!closed && !token.IsCancellationRequested && version == revision)
            {
                if (PreviewImage.Source is not null) ShowMessage(exception.Message);
                else
                {
                    PreviewStatus.Text = exception.Message;
                    PreviewStatus.Foreground = Brush(dark ? "#ffb4ab" : "#c42b1c");
                }
            }
        }
        finally
        {
            if (ReferenceEquals(previewCancellation, cancellation))
            {
                previewCancellation = null;
                if (!closed) UpdateButtons();
            }
            cancellation.Dispose();
        }
    }

    private void UpdateButtons()
    {
        InsertButton.IsEnabled = renderedMath is not null && !IsInserting && canRetry && !lifetime.IsCancellationRequested;
        InputPanel.IsEnabled = ToolsPanel.IsEnabled = WorkspaceTabs.IsEnabled = !IsInserting;
        CloseButton.IsEnabled = ToolsButton.IsEnabled = CompactPage.IsEnabled = !IsInserting;
        InsertRing.IsActive = IsInserting;
        InsertRing.Visibility = IsInserting ? Visibility.Visible : Visibility.Collapsed;
    }
    private void BeginInsert()
    {
        if (closed || !InsertButton.IsEnabled || IsInserting || renderedMath is null) return;
        IsInserting = true;
        UpdateButtons();
        insertionTask = InsertAsync((JsonObject)renderedMath.DeepClone());
    }
    private async Task InsertAsync(JsonObject math)
    {
        bool succeeded = false;
        try
        {
            await insert(new JsonObject { ["kind"] = "math", ["math"] = math }, lifetime.Token);
            succeeded = true;
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception exception)
        {
            canRetry = exception is not TimeoutException;
            ShowMessage(canRetry ? exception.Message : AppText.Get("TheCanvasHasNotConfirmed_c6ba6b5"));
        }
        finally { IsInserting = false; if (!closed) UpdateButtons(); }
        if (succeeded && !closed && !lifetime.IsCancellationRequested) CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private void SwitchWorkspace(bool function)
    {
        functionWorkspace = function;
        FormulaTab.IsChecked = !function;
        FunctionTab.IsChecked = function;
        FormulaPanel.Visibility = function ? Visibility.Collapsed : Visibility.Visible;
        FunctionPanel.Visibility = function ? Visibility.Visible : Visibility.Collapsed;
        SetToolModes();
        SchedulePreview(clearPreview: true);
    }
    private void SetToolModes()
    {
        buildingTools = true;
        ToolMode.Items.Clear();
        ToolMode.Items.Add(functionWorkspace ? "Plot settings" : "Quick input");
        ToolMode.Items.Add("Templates");
        ToolMode.SelectedIndex = 0;
        buildingTools = false;
        BuildTools();
    }
    private void BuildTools()
    {
        if (buildingTools) return;
        ToolItems.Children.Clear();
        bool templates = ToolMode.SelectedIndex == 1;
        TemplateSearch.Visibility = templates ? Visibility.Visible : Visibility.Collapsed;
        if (templates)
        {
            string query = TemplateSearch.Text.Trim();
            foreach (var template in (functionWorkspace ? MathInputLibrary.Functions : MathInputLibrary.Formulas).Where(item =>
                $"{item.Title} {item.Category} {item.Source}".Contains(query, StringComparison.OrdinalIgnoreCase)))
            {
                StackPanel label = new() { Spacing = 4 };
                label.Children.Add(new TextBlock { Text = template.Title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
                label.Children.Add(new TextBlock { Text = template.Category, FontSize = 12, Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"] });
                label.Children.Add(new TextBlock { Text = template.Source, FontSize = 12, FontFamily = new FontFamily("Consolas"), MaxLines = 2, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"] });
                Button button = new() { Content = label, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(12) };
                ToolTipService.SetToolTip(button, template.Source);
                button.Click += (_, _) =>
                {
                    if (functionWorkspace) AddCurve(template.Source);
                    else SourceBox.Text = template.Source;
                    if (compact) CompactPage.SelectedIndex = 0;
                };
                ToolItems.Children.Add(button);
            }
            if (ToolItems.Children.Count == 0) ToolItems.Children.Add(new TextBlock { Text = AppText.Get("NoMatchingTemplates_2c21a55"), TextWrapping = TextWrapping.Wrap });
        }
        else if (functionWorkspace) BuildPlotSettings();
        else
        {
            foreach (var section in MathInputLibrary.Sections)
            {
                ToolItems.Children.Add(new TextBlock { Text = section.Title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
                Grid buttons = new() { ColumnSpacing = 6, RowSpacing = 6 };
                for (int column = 0; column < 4; column++) buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                for (int row = 0; row < (section.Snippets.Length + 3) / 4; row++) buttons.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                for (int index = 0; index < section.Snippets.Length; index++)
                {
                    var snippet = section.Snippets[index];
                    Button button = new() { Content = snippet.Label, Padding = new Thickness(6), HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 0 };
                    ToolTipService.SetToolTip(button, snippet.Source);
                    button.Click += (_, _) =>
                    {
                        string separator = SourceBox.Text.Length == 0 || char.IsWhiteSpace(SourceBox.Text[^1]) ? "" : " ";
                        if (SourceBox.Text.Length + separator.Length + snippet.Source.Length > SourceBox.MaxLength) { ShowMessage(AppText.Get("TheExpressionIsLimitedTo_74799d2")); return; }
                        SourceBox.Text += separator + snippet.Source;
                        SourceBox.SelectionStart = SourceBox.Text.Length;
                        if (compact) CompactPage.SelectedIndex = 0;
                        FocusEditor();
                    };
                    Grid.SetColumn(button, index % 4); Grid.SetRow(button, index / 4); buttons.Children.Add(button);
                }
                ToolItems.Children.Add(buttons);
            }
        }
    }

    private void BuildFunctionRows()
    {
        FunctionRows.Children.Clear();
        foreach (var curve in curves)
        {
            Grid row = new() { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Button colorButton = CreateColorPicker(curve.Color, value => { curve.Color = value; SchedulePreview(); }, "Function color");
            TextBox expression = new() { Text = curve.Expression, MaxLength = 10_000, FontFamily = new FontFamily("Consolas"), PlaceholderText = AppText.Get("YSinX_e196441"), MinWidth = 0 };
            AutomationProperties.SetName(expression, AppText.Get("FunctionExpression_77eac89"));
            expression.TextChanged += (_, _) => { curve.Expression = expression.Text; SchedulePreview(); };
            Button remove = new() { Content = new FontIcon { Glyph = "\uE711", FontSize = 12 }, Width = 32, MinWidth = 32, Padding = new Thickness(0), IsEnabled = curves.Count > 1, Style = (Style)Application.Current.Resources["SubtleButtonStyle"] };
            AutomationProperties.SetName(remove, AppText.Get("RemoveFunction_2ce5c3d"));
            remove.Click += (_, _) => { curves.Remove(curve); BuildFunctionRows(); SchedulePreview(); };
            Grid.SetColumn(expression, 1); Grid.SetColumn(remove, 2);
            row.Children.Add(colorButton); row.Children.Add(expression); row.Children.Add(remove);
            FunctionRows.Children.Add(row);
        }
        AddFunctionButton.IsEnabled = curves.Count < 32;
    }
    private void AddCurve(string? expression = null)
    {
        if (curves.Count >= 32) return;
        string[] defaults = ["y = x", "y = x^2", @"y = \sin(x)", @"y = \cos(x)"];
        curves.Add(new Curve(expression ?? defaults[curves.Count % defaults.Length], MathInputLibrary.FunctionColors[curves.Count % MathInputLibrary.FunctionColors.Length]));
        BuildFunctionRows();
        SchedulePreview();
    }
    private void BuildPlotSettings()
    {
        foreach (string axis in new[] { "x", "y" })
        {
            ToolItems.Children.Add(new TextBlock { Text = axis.ToUpperInvariant() + AppText.Get("Axis_f721008"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            foreach (var (suffix, label) in new[] { ("Min", "Minimum"), ("Max", "Maximum"), ("Label", "Label") })
            {
                string key = axis + suffix;
                Grid row = new() { ColumnSpacing = 12 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
                row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
                TextBox value = new() { Text = plotSettings[key], MaxLength = suffix == "Label" ? 100 : 32, MinWidth = 0 };
                AutomationProperties.SetName(value, axis.ToUpperInvariant() + AppText.Get("Axis_118ae97") + label.ToLowerInvariant());
                value.TextChanged += (_, _) => { plotSettings[key] = value.Text; SchedulePreview(); };
                Grid.SetColumn(value, 1); row.Children.Add(value); ToolItems.Children.Add(row);
            }
        }
        ToggleSwitch grid = new() { IsOn = showGrid, OnContent = "", OffContent = "", MinWidth = 0, HorizontalAlignment = HorizontalAlignment.Right };
        grid.Toggled += (_, _) => { showGrid = grid.IsOn; SchedulePreview(); };
        ToolItems.Children.Add(SettingRow("Grid", grid));
        StackPanel background = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
        CheckBox transparent = new() { Content = AppText.Get("Transparent_aac7e89"), IsChecked = plotBackground is null };
        Button picker = CreateColorPicker(plotBackground ?? "#ffffff", value => { plotBackground = value; transparent.IsChecked = false; SchedulePreview(); }, "Plot background");
        transparent.Click += (_, _) => { plotBackground = transparent.IsChecked == true ? null : "#ffffff"; SchedulePreview(); };
        background.Children.Add(transparent); background.Children.Add(picker);
        ToolItems.Children.Add(new TextBlock { Text = AppText.Get("Background_ea2b8a8"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        ToolItems.Children.Add(background);
    }
    private static Grid SettingRow(string label, FrameworkElement control)
    {
        Grid row = new();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(control, 1); row.Children.Add(control);
        return row;
    }
    private void BuildFormulaColors()
    {
        FormulaColors.Children.Clear();
        foreach (string value in new[] { "#1e1e1e", "#e03131", "#2f9e44", "#1971c2" })
        {
            Button button = new() { Content = Swatch(value), Tag = value, Width = 28, Height = 28, MinWidth = 28, Padding = new Thickness(3) };
            AutomationProperties.SetName(button, AppText.Get("FormulaColor_775fa92") + value);
            ToolTipService.SetToolTip(button, value);
            button.Click += (_, _) => { formulaColor = value; BuildFormulaColors(); SchedulePreview(); };
            FormulaColors.Children.Add(button);
        }
        FormulaColors.Children.Add(CreateColorPicker(formulaColor, value => { formulaColor = value; UpdateFormulaColorSelection(); SchedulePreview(); }, "Custom formula color"));
        UpdateFormulaColorSelection();
    }
    private void UpdateFormulaColorSelection()
    {
        foreach (Button button in FormulaColors.Children.OfType<Button>())
        {
            bool selected = button.Tag is string color && color == formulaColor;
            button.BorderThickness = new Thickness(selected ? 2 : 1);
            button.BorderBrush = selected ? (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"] : Brush("#606060");
        }
    }
    private static Button CreateColorPicker(string color, Action<string> changed, string name)
    {
        Button button = new() { Content = Swatch(color), Width = 32, Height = 32, MinWidth = 32, Padding = new Thickness(4) };
        AutomationProperties.SetName(button, name); ToolTipService.SetToolTip(button, name);
        ColorPicker picker = new() { Color = Brush(color).Color, IsAlphaEnabled = false, IsMoreButtonVisible = false, MaxWidth = 280 };
        button.Flyout = new Flyout { Content = picker };
        picker.ColorChanged += (_, args) => { string value = $"#{args.NewColor.R:x2}{args.NewColor.G:x2}{args.NewColor.B:x2}"; button.Content = Swatch(value); changed(value); };
        return button;
    }
    private static Border Swatch(string value) => new() { Width = 18, Height = 18, CornerRadius = new CornerRadius(3), Background = Brush(value), BorderBrush = Brush("#808080"), BorderThickness = new Thickness(1) };
    private static SolidColorBrush Brush(string value) => new(Windows.UI.Color.FromArgb(255, Convert.ToByte(value.Substring(1, 2), 16), Convert.ToByte(value.Substring(3, 2), 16), Convert.ToByte(value.Substring(5, 2), 16)));

    private async void Paste_Click(object sender, RoutedEventArgs args)
    {
        try
        {
            var clipboard = Clipboard.GetContent();
            if (!clipboard.Contains(StandardDataFormats.Text)) { ShowMessage(AppText.Get("TheClipboardHasNoText_f935043")); return; }
            string text = await clipboard.GetTextAsync();
            if (closed || IsInserting || lifetime.IsCancellationRequested) return;
            if (text.Length > SourceBox.MaxLength) throw new InvalidOperationException(AppText.Get("TheExpressionIsLimitedTo_74799d2"));
            SourceBox.Text = text;
            SourceBox.SelectionStart = text.Length;
            FocusEditor();
        }
        catch (Exception exception) { if (!closed) ShowMessage(exception.Message); }
    }
    private void ShowMessage(string message) { MessageBar.Message = message; MessageBar.Severity = InfoBarSeverity.Error; MessageBar.IsOpen = true; MessageBar.Visibility = Visibility.Visible; }
    private void View_SizeChanged(object sender, SizeChangedEventArgs args) { if (initialized) { compact = args.NewSize.Width < 720 || args.NewSize.Height < 420; UpdateLayoutMode(); } }
    private void UpdateLayoutMode()
    {
        CompactPage.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        ToolsButton.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        int page = CompactPage.SelectedIndex;
        bool narrow = ActualWidth < 400;
        Grid.SetRow(CompactPage, narrow ? 1 : 0);
        Grid.SetColumn(CompactPage, narrow ? 0 : 1);
        Grid.SetColumnSpan(CompactPage, narrow ? 2 : 1);
        CompactPage.HorizontalAlignment = narrow ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
        Grid.SetRow(EditorActions, narrow ? 1 : 0);
        Grid.SetColumn(EditorActions, narrow ? 0 : 1);
        Grid.SetColumnSpan(EditorActions, narrow ? 3 : 2);
        Grid.SetColumnSpan(FormulaColors, narrow ? 3 : 1);
        bool tools = compact ? page == 2 : ToolsButton.IsChecked == true;
        ContentGrid.ColumnDefinitions[1].Width = new GridLength(!compact && tools ? 300 : 0);
        ContentGrid.ColumnSpacing = !compact && tools ? 16 : 0;
        Grid.SetColumn(ToolsPanel, compact ? 0 : 1);
        ToolsPanel.Visibility = tools ? Visibility.Visible : Visibility.Collapsed;
        EditorPanel.Visibility = compact && page == 2 ? Visibility.Collapsed : Visibility.Visible;
        PreviewPanel.Visibility = !compact || page == 1 ? Visibility.Visible : Visibility.Collapsed;
        InputPanel.Visibility = !compact || page == 0 ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetRow(InputPanel, compact ? 0 : 1);
    }
    private void Formula_Click(object sender, RoutedEventArgs args) => SwitchWorkspace(false);
    private void Function_Click(object sender, RoutedEventArgs args) => SwitchWorkspace(true);
    private void Tools_Click(object sender, RoutedEventArgs args) => UpdateLayoutMode();
    private void Page_Changed(object sender, SelectionChangedEventArgs args) { if (initialized) UpdateLayoutMode(); }
    private void ToolMode_Changed(object sender, SelectionChangedEventArgs args) { if (initialized) BuildTools(); }
    private void TemplateSearch_Changed(object sender, TextChangedEventArgs args) { if (initialized) BuildTools(); }
    private void AddFunction_Click(object sender, RoutedEventArgs args) => AddCurve();
    private void Clear_Click(object sender, RoutedEventArgs args) { SourceBox.Text = ""; FocusEditor(); }
    private void Close_Click(object sender, RoutedEventArgs args) { if (!IsInserting) CloseRequested?.Invoke(this, EventArgs.Empty); }
    private void Insert_Click(object sender, RoutedEventArgs args) => BeginInsert();
    private void Cancel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) { args.Handled = true; if (!IsInserting) CloseRequested?.Invoke(this, EventArgs.Empty); }
    private void Insert_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) { args.Handled = true; BeginInsert(); }
    private void Message_Closed(InfoBar sender, InfoBarClosedEventArgs args) => MessageBar.Visibility = Visibility.Collapsed;
}
