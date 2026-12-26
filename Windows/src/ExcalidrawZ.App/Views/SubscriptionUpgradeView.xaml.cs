using System.Globalization;
using System.Numerics;
using ExcalidrawZ.Domain.Subscriptions;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace ExcalidrawZ.App.Views;

public enum SubscriptionUpgradeReason
{
    Manual,
    SavedRoomLimit,
    ConnectedRoomLimit,
    Presentation,
    Mcp,
    OptimizedByok,
}

public sealed partial class SubscriptionUpgradeView : UserControl, IDisposable
{
    private sealed record PlanCard(
        SubscriptionPlan Plan, Grid Surface, Button Button, StackPanel LabelPanel,
        StackPanel PricePanel, TextBlock Description, TextBlock Price, TextBlock Period,
        Border Badge, TextBlock BadgeText)
    {
        public bool Selected { get; set; }
    }

    private readonly PaywallSelection selection;
    private readonly List<PlanCard> cards = [];
    private readonly List<ToggleButton> maxTierButtons = [];
    private bool isDisposed;

    public SubscriptionUpgradeView(SubscriptionUpgradeReason reason, SubscriptionPlan currentPlan = SubscriptionPlan.Free)
    {
        selection = new(currentPlan);
        InitializeComponent();
        AutomationProperties.SetHelpText(PaywallSurface, reason switch
        {
            SubscriptionUpgradeReason.Manual => AppText.Get("CompareStarterProAndMax_ffc802e"),
            SubscriptionUpgradeReason.SavedRoomLimit => AppText.Get("FreeIncludesOneSavedCollaboration_fffe8c2"),
            SubscriptionUpgradeReason.ConnectedRoomLimit => AppText.Get("FreeSupportsOneConnectedRoom_8167685"),
            SubscriptionUpgradeReason.Presentation => AppText.Get("PresentationIsIncludedWithStarter_ad1a217"),
            SubscriptionUpgradeReason.Mcp => AppText.Get("OptimizedMCPServicesAreIncluded_2aee954"),
            SubscriptionUpgradeReason.OptimizedByok => AppText.Get("CompareStarterProAndMax_ffc802e"),
            _ => throw new ArgumentOutOfRangeException(nameof(reason)),
        });
        foreach (SubscriptionPlan plan in new[] { SubscriptionPlan.Starter, SubscriptionPlan.Pro, SubscriptionPlan.Max })
            AddPlanCard(plan);
        Loaded += View_Loaded;
        Unloaded += View_Unloaded;
        ActualThemeChanged += View_ActualThemeChanged;
        SizeChanged += View_SizeChanged;
        RenderSelection();
    }

    public event EventHandler? CloseRequested;
    public void FocusInitialControl() => cards.First(card => selection.IsCardSelected(card.Plan)).Button.Focus(FocusState.Programmatic);

    private void AddPlanCard(SubscriptionPlan plan)
    {
        PaywallPlan product = selection.PlanForCard(plan);
        Grid surface = new();
        Grid layout = new() { ColumnSpacing = 12, RowSpacing = 4 };
        foreach (GridLength width in new[] { new GridLength(1, GridUnitType.Star), GridLength.Auto })
            layout.ColumnDefinitions.Add(new() { Width = width });
        layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        TextBlock title = new() { Text = plan == SubscriptionPlan.Max ? AppText.Get("Max_a1a5936") : product.Title, FontSize = 18, FontWeight = FontWeights.SemiBold };
        TextBlock badgeText = new() { FontSize = 9, FontWeight = FontWeights.SemiBold };
        Border badge = new() { Child = badgeText, Padding = new(7, 3, 7, 3), CornerRadius = new(12), VerticalAlignment = VerticalAlignment.Center };
        StackPanel heading = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
        heading.Children.Add(title); heading.Children.Add(badge);
        TextBlock description = new() { FontSize = 12, LineHeight = 16, TextWrapping = TextWrapping.WrapWholeWords, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis };
        description.Foreground = ThemeBrush("TextFillColorSecondaryBrush");
        StackPanel label = new() { Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        label.Children.Add(heading); label.Children.Add(description);
        layout.Children.Add(label);
        TextBlock price = new() { FontSize = 18, FontWeight = FontWeights.Bold, TextAlignment = TextAlignment.Right };
        TextBlock period = new() { FontSize = 11, TextAlignment = TextAlignment.Right };
        period.Foreground = ThemeBrush("TextFillColorSecondaryBrush");
        StackPanel pricePanel = new() { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, MinWidth = 90 };
        pricePanel.Children.Add(price); pricePanel.Children.Add(period);
        Grid.SetColumn(pricePanel, 1); layout.Children.Add(pricePanel);
        Button button = new() { Content = layout, Style = (Style)Resources["PaywallPlanButtonStyle"] };
        button.Click += (_, _) => { selection.SelectPlan(selection.PlanForCard(plan).Plan); RenderSelection(); };
        surface.Children.Add(button);
        PlanCard card = new(plan, surface, button, label, pricePanel, description, price, period, badge, badgeText);
        cards.Add(card);
        surface.SizeChanged += (_, _) => UpdateCardLayout(card);
        if (plan == SubscriptionPlan.Max)
        {
            Grid segments = new() { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new(0, 8, 10, 0), ColumnSpacing = 2 };
            segments.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            segments.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            foreach (PaywallMaxTier tier in Enum.GetValues<PaywallMaxTier>())
            {
                ToggleButton toggle = new()
                {
                    Content = tier == PaywallMaxTier.Standard ? "3x" : "10x", Tag = tier,
                    Style = (Style)Resources["PaywallSegmentStyle"], Padding = new(7, 3, 7, 3), MinHeight = 22, FontSize = 10,
                };
                Grid.SetColumn(toggle, maxTierButtons.Count);
                toggle.Click += (_, _) => { selection.SelectMaxTier(tier); RenderSelection(); };
                AutomationProperties.SetName(toggle, tier == PaywallMaxTier.Standard ? AppText.Get("MaxXAICredits_ca70158") : AppText.Get("MaxXAICredits_2cf066e"));
                segments.Children.Add(toggle); maxTierButtons.Add(toggle);
            }
            surface.Children.Add(segments);
        }
        PlanCards.Children.Add(surface);
    }

    private void RenderSelection()
    {
        if (isDisposed) return;
        MonthlyButton.IsChecked = selection.BillingPeriod == PaywallBillingPeriod.Monthly;
        YearlyButton.IsChecked = selection.BillingPeriod == PaywallBillingPeriod.Yearly;
        foreach (ToggleButton toggle in maxTierButtons) toggle.IsChecked = (PaywallMaxTier)toggle.Tag == selection.MaxTier;
        foreach (PlanCard card in cards)
        {
            PaywallPlan plan = selection.PlanForCard(card.Plan);
            bool selected = selection.IsCardSelected(card.Plan);
            Color accent = PlanAccent(card.Plan);
            card.Description.Text = PaywallSelection.GetPlan(card.Plan).Description;
            card.Description.Foreground = card.Period.Foreground = ThemeBrush("TextFillColorSecondaryBrush");
            card.Price.Text = Usd(plan.MonthlyEquivalent(selection.BillingPeriod)) + AppText.Get("Mo_dcc9543");
            card.Period.Text = selection.BillingPeriod == PaywallBillingPeriod.Yearly ? AppText.Get("BilledYearly_3e1e3a3") : AppText.Get("BilledMonthly_69ea677");
            card.Button.Background = PlanFill(accent, selected);
            card.Button.BorderBrush = PlanStroke(accent, selected);
            bool current = selection.IsCurrentCard(card.Plan);
            bool recommended = card.Plan == SubscriptionPlan.Pro && selection.CurrentPlan < SubscriptionPlan.Pro;
            card.Badge.Visibility = current || recommended ? Visibility.Visible : Visibility.Collapsed;
            card.BadgeText.Text = current ? AppText.Get("CurrentPlan_5d85632") : AppText.Get("Recommended_d70604e");
            card.BadgeText.Foreground = ActualTheme == ElementTheme.Dark ? ThemeBrush("TextFillColorPrimaryBrush") : new SolidColorBrush(accent);
            card.Badge.Background = new SolidColorBrush(WithAlpha(accent, ActualTheme == ElementTheme.Dark ? (byte)90 : (byte)30));
            if (new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast)
            {
                card.BadgeText.Foreground = ThemeBrush("TextFillColorPrimaryBrush");
                card.Badge.Background = ThemeBrush("ControlFillColorDefaultBrush");
            }
            AutomationProperties.SetName(card.Button, $"{plan.Title}, {card.Price.Text}, {card.Period.Text}{(selected ? ", selected" : "")}");
            AutomationProperties.SetHelpText(card.Button, plan.Description);
            UpdateCardScale(card, selected);
        }
        foreach (ToggleButton toggle in maxTierButtons)
            toggle.Foreground = ThemeBrush(toggle.IsChecked == true ? "TextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush");
        MonthlyButton.Foreground = ThemeBrush(MonthlyButton.IsChecked == true ? "TextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush");
        YearlyButton.Foreground = ThemeBrush(YearlyButton.IsChecked == true ? "TextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush");
        CurrentPlanLabel.Text = AppText.Get("CurrentPlan_aeb724a") + (selection.CurrentPlan == SubscriptionPlan.Free ? AppText.Get("Free_f411a1f") : PaywallSelection.GetPlan(selection.CurrentPlan).Title);
        BillingSummary.Text = selection.BillingPeriod == PaywallBillingPeriod.Yearly
            ? AppText.Format("BilledYearly_62793da", Usd(selection.Selected.YearlyReferencePrice))
            : AppText.Format("BilledMonthly_c2c6407", Usd(selection.Selected.MonthlyReferencePrice));
        RenderFeatures();
    }

    private void RenderFeatures()
    {
        BaselineFeatures.Children.Clear(); SupplementFeatures.Children.Clear();
        AddFeature(BaselineFeatures, new("workspace", "Complete canvas workspace", "Unlimited drawing, organizing, and file workflows."));
        bool optimizedBaseline = selection.BaselinePlan >= SubscriptionPlan.Starter;
        AddMcpFeature(BaselineFeatures, optimizedBaseline);
        foreach (PaywallFeature feature in selection.BaselineFeatures) AddFeature(BaselineFeatures, feature);
        if (!optimizedBaseline && selection.SupplementPlan >= SubscriptionPlan.Starter) AddMcpFeature(SupplementFeatures, optimized: true);
        foreach (PaywallFeature feature in selection.SupplementFeatures) AddFeature(SupplementFeatures, feature);
        PlanDelta.Visibility = SupplementFeatures.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        string title = selection.SupplementPlan == SubscriptionPlan.Max ? AppText.Get("MaxX_834955f") : PaywallSelection.GetPlan(selection.SupplementPlan).Title;
        SupplementTitle.Text = AppText.Get("WITH_8872ee1") + title.ToUpperInvariant();
    }

    private void AddMcpFeature(StackPanel panel, bool optimized) => AddFeature(panel, optimized
        ? new("mcp", "Optimized MCP Services", "Starter unlocks ExcalidrawZ-optimized MCP services for richer canvas control and native workflows.")
        : new("mcp", "Basic MCP Services", "Basic MCP support mirrors excalidraw-mcp, so compatible AI apps can draw into ExcalidrawZ with the same tool flow."));

    private void AddFeature(StackPanel panel, PaywallFeature feature)
    {
        Grid row = new() { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new() { Width = new(24) }); row.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        row.Children.Add(CreateFeatureIcon(feature.Id));
        StackPanel text = new() { Spacing = 2 };
        Grid heading = new() { ColumnSpacing = 6 };
        heading.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        heading.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        heading.Children.Add(new TextBlock { Text = feature.Title, FontSize = 14, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.WrapWholeWords });
        if (feature.Id == "mcp")
        {
            Button help = new() { Content = new FontIcon { Glyph = "\uE897", FontSize = 11 }, Padding = new(0), Width = 18, Height = 18, MinWidth = 18, MinHeight = 18,
                Style = (Style)Application.Current.Resources["SubtleButtonStyle"] };
            help.Flyout = new Flyout { Content = new TextBlock { Text = feature.Description + AppText.Get("MCPServicesAreNotAvailable_6def04f"), TextWrapping = TextWrapping.WrapWholeWords, MaxWidth = 260 } };
            AutomationProperties.SetName(help, AppText.Get("AboutMCPServices_24bffaa")); Grid.SetColumn(help, 1); heading.Children.Add(help);
        }
        text.Children.Add(heading);
        TextBlock description = new() { Text = feature.Description, FontSize = 12, LineHeight = 16, TextWrapping = TextWrapping.WrapWholeWords };
        description.Foreground = ThemeBrush("TextFillColorSecondaryBrush");
        text.Children.Add(description); Grid.SetColumn(text, 1); row.Children.Add(text); panel.Children.Add(row);
    }

    private void BillingPeriod_Click(object sender, RoutedEventArgs args)
    {
        selection.SetBillingPeriod(ReferenceEquals(sender, YearlyButton) ? PaywallBillingPeriod.Yearly : PaywallBillingPeriod.Monthly);
        RenderSelection();
    }

    private void View_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        bool compact = args.NewSize.Width < 840;
        PaywallLayout.Padding = compact ? new(24, 52, 24, 28) : new(44, 48, 44, 36);
        PaywallLayout.ColumnDefinitions[1].Width = compact ? new(0) : new(390);
        PaywallLayout.ColumnSpacing = compact ? 0 : 52;
        Grid.SetColumn(PlanPicker, compact ? 0 : 1); Grid.SetRow(PlanPicker, compact ? 1 : 0);
        PlanPicker.Margin = compact ? new(0, 32, 0, 0) : new(0);
        Headline.FontSize = compact ? 36 : 44;
        Subtitle.FontSize = compact ? 16 : 18;
        LegalLinks.Orientation = args.NewSize.Width < 390 ? Orientation.Vertical : Orientation.Horizontal;
        UpdateAurora();
    }

    private static void UpdateCardLayout(PlanCard card)
    {
        bool compact = card.Surface.ActualWidth < 340;
        Grid.SetRow(card.PricePanel, compact ? 1 : 0); Grid.SetColumn(card.PricePanel, compact ? 0 : 1);
        Grid.SetColumnSpan(card.LabelPanel, compact ? 2 : 1);
        card.PricePanel.HorizontalAlignment = compact ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        card.Price.TextAlignment = card.Period.TextAlignment = compact ? TextAlignment.Left : TextAlignment.Right;
        card.PricePanel.Margin = new(0, compact ? 8 : card.Plan == SubscriptionPlan.Max ? 22 : 0, 0, 0);
        ElementCompositionPreview.GetElementVisual(card.Surface).CenterPoint = new((float)card.Surface.ActualWidth / 2, (float)card.Surface.ActualHeight / 2, 0);
    }

    private static void UpdateCardScale(PlanCard card, bool selected)
    {
        var visual = ElementCompositionPreview.GetElementVisual(card.Surface);
        Vector3 scale = new(selected ? 1.015f : 1);
        if (card.Selected != selected && card.Surface.IsLoaded && AnimationsEnabled())
        {
            var animation = visual.Compositor.CreateVector3KeyFrameAnimation();
            animation.Duration = TimeSpan.FromMilliseconds(200); animation.InsertKeyFrame(1, scale);
            visual.StartAnimation("Scale", animation);
        }
        else if (card.Selected != selected) { visual.StopAnimation("Scale"); visual.Scale = scale; }
        card.Selected = selected;
    }

    private static string Usd(decimal amount) => amount.ToString("C2", CultureInfo.GetCultureInfo("en-US"));
    private Brush ThemeBrush(string key)
    {
        if (key.StartsWith("TextFillColor", StringComparison.Ordinal))
        {
            if (new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast)
                return new SolidColorBrush(new Windows.UI.ViewManagement.UISettings().UIElementColor(Windows.UI.ViewManagement.UIElementType.WindowText));
            byte alpha = key == "TextFillColorPrimaryBrush" ? (byte)255 : key == "TextFillColorSecondaryBrush" ? (byte)165 : (byte)115;
            return new SolidColorBrush(ActualTheme == ElementTheme.Dark ? Color.FromArgb(alpha, 255, 255, 255) : Color.FromArgb(alpha, 0, 0, 0));
        }
        return (Brush)Application.Current.Resources[key];
    }
    private void View_Loaded(object sender, RoutedEventArgs args) { RenderSelection(); UpdateAurora(); }
    private void View_Unloaded(object sender, RoutedEventArgs args) => ReleaseAurora();
    private void View_ActualThemeChanged(FrameworkElement sender, object args) { RenderSelection(); ReleaseAurora(); UpdateAurora(); }

    public void Dispose()
    {
        if (isDisposed) return;
        isDisposed = true;
        Loaded -= View_Loaded; Unloaded -= View_Unloaded; ActualThemeChanged -= View_ActualThemeChanged; SizeChanged -= View_SizeChanged;
        ReleaseAurora();
        GC.SuppressFinalize(this);
    }

    private void Close_Click(object sender, RoutedEventArgs args) => CloseRequested?.Invoke(this, EventArgs.Empty);
    private void Close_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }
}
