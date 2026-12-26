using System.Globalization;
using ExcalidrawZ.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace ExcalidrawZ.App.Views;

internal sealed class AIUsageSettingsView : StackPanel
{
    private readonly AIUsageGauge gauge = new();
    private readonly TextBlock subtitle = SettingsFormLayout.Text(AppText.Get("UpgradeForAHigherMonthly_bafcd14"));
    private readonly TextBlock chartStatus = SettingsFormLayout.Text(AppText.Get("LoadingFullHistory_75ad221"));
    private readonly Grid chart = new() { Height = 120 };
    private readonly SettingsFormGroup activity = new();
    private readonly SettingsSegmentedControl grouping = new(AppText.Get("AIUsageGrouping"),
        [AppText.Get("AIUsageRecent"), AppText.Get("AIUsageFiles")], segmentWidth: 68) { Visibility = Visibility.Collapsed };
    private readonly TextBlock failure = SettingsFormLayout.Text("", "SettingsErrorValueStyle");
    private readonly Button retry = new() { Content = AppText.Get("Retry"), HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed };
    private IReadOnlyList<AIUsageTransaction> transactions = [];
    private int totalCount, shown = 20;
    internal bool IsComplete { get; private set; }
    internal event Action? RetryRequested;

    internal AIUsageSettingsView(FrameworkElement tabs, Func<Task> upgrade)
    {
        Spacing = 22;
        Grid summary = new() { ColumnSpacing = 16, RowSpacing = 12, ColumnDefinitions = { new() { Width = GridLength.Auto }, new() { Width = new(1, GridUnitType.Star) } }, RowDefinitions = { new() { Height = GridLength.Auto }, new() { Height = GridLength.Auto } } };
        summary.Children.Add(gauge);
        StackPanel plan = new() { Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        StackPanel title = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
        title.Children.Add(new TextBlock { Text = AppText.Get("AIUsage_c597138"), FontSize = 18, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        title.Children.Add(new Border { Style = (Style)Application.Current.Resources["SettingsSegmentedTrackStyle"], Padding = new(8, 3, 8, 3), Child = new TextBlock { Text = AppText.Get("Free_f411a1f"), FontSize = 12 }, VerticalAlignment = VerticalAlignment.Center });
        plan.Children.Add(title); plan.Children.Add(subtitle); Grid.SetColumn(plan, 1); summary.Children.Add(plan);
        summary.SizeChanged += (_, args) => { bool narrow = args.NewSize.Width < 390; summary.RowSpacing = narrow ? 12 : 0; Grid.SetRow(plan, narrow ? 1 : 0); Grid.SetColumn(plan, narrow ? 0 : 1); Grid.SetColumnSpan(plan, narrow ? 2 : 1); };
        StackPanel accessories = new() { Spacing = 12, HorizontalAlignment = HorizontalAlignment.Right };
        accessories.Children.Add(tabs);
        Button upgradeButton = new() { Content = AppText.Get("Upgrade_7ec0261"), HorizontalAlignment = HorizontalAlignment.Right, Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        upgradeButton.Click += async (_, _) => await upgrade(); accessories.Children.Add(upgradeButton);
        Grid header = new() { ColumnSpacing = 22, RowSpacing = 12, ColumnDefinitions = { new() { Width = new(1, GridUnitType.Star) }, new() { Width = GridLength.Auto } }, RowDefinitions = { new() { Height = GridLength.Auto }, new() { Height = GridLength.Auto } } };
        header.Children.Add(summary); Grid.SetColumn(accessories, 1); header.Children.Add(accessories);
        header.SizeChanged += (_, args) => { bool narrow = args.NewSize.Width < 640; header.RowSpacing = narrow ? 12 : 0; Grid.SetColumnSpan(summary, narrow ? 2 : 1); Grid.SetRow(accessories, narrow ? 1 : 0); Grid.SetColumn(accessories, narrow ? 0 : 1); Grid.SetColumnSpan(accessories, narrow ? 2 : 1); };
        Children.Add(header);
        StackPanel daily = new() { Spacing = 8 };
        Grid chartHeader = new() { ColumnSpacing = 12, ColumnDefinitions = { new() { Width = new(1, GridUnitType.Star) }, new() { Width = GridLength.Auto } } };
        chartHeader.Children.Add(SettingsFormLayout.Text(AppText.Get("DailyCredits_a6f0c7d"), "SettingsSectionHeaderStyle")); Grid.SetColumn(chartStatus, 1); chartHeader.Children.Add(chartStatus);
        daily.Children.Add(chartHeader); daily.Children.Add(chart); AutomationProperties.SetName(chart, AppText.Get("DailyCreditsLastDays_9cc554e")); Children.Add(daily);
        Grid activityHeader = new() { ColumnSpacing = 12, ColumnDefinitions = { new() { Width = new(1, GridUnitType.Star) }, new() { Width = GridLength.Auto } } };
        activityHeader.Children.Add(SettingsFormLayout.Text(AppText.Get("Activity_38da150"), "SettingsSectionHeaderStyle")); Grid.SetColumn(grouping, 1); activityHeader.Children.Add(grouping);
        StackPanel activitySection = new() { Spacing = 10 }; activitySection.Children.Add(activityHeader); activitySection.Children.Add(activity); Children.Add(activitySection);
        failure.Visibility = Visibility.Collapsed; Children.Add(failure); Children.Add(retry);
        retry.Click += (_, _) => RetryRequested?.Invoke(); grouping.SelectionChanged += _ => RenderActivity();
        activity.Add(SettingsFormLayout.Row(AppText.Get("Loading_ba3bbbe"))); DrawChart();
    }

    internal void SetCredits(double balance, double? quota, double purchased, double used, DateTimeOffset? reset)
    {
        gauge.SetCredits(balance, quota, purchased);
        subtitle.Text = quota is { } value ? AppText.Format("NOfNCreditsUsed_4d90c1a", used, value) + (reset is { } day ? AppText.Format("ResetsD_c48e100", day) : "") : AppText.Get("UpgradeForAHigherMonthly_bafcd14");
    }
    internal void SetTransactions(IReadOnlyList<AIUsageTransaction> values, int total, bool complete)
    {
        transactions = values; totalCount = total; IsComplete = complete;
        grouping.Visibility = values.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        chartStatus.Text = complete ? AppText.Get("LastDays_0603dec") : AppText.Get("LoadingFullHistory_75ad221");
        failure.Visibility = retry.Visibility = Visibility.Collapsed; DrawChart(); RenderActivity();
    }
    internal void ShowError(string message)
    {
        chartStatus.Text = AppText.Get("FullHistoryUnavailable_d9a2f65"); failure.Text = message;
        failure.Visibility = retry.Visibility = Visibility.Visible;
        if (transactions.Count == 0) { activity.Clear(); activity.Add(SettingsFormLayout.Row(AppText.Get("UnableToLoadActivity_a36d0aa"))); }
    }
    private void DrawChart()
    {
        chart.Children.Clear(); chart.ColumnDefinitions.Clear();
        chart.ColumnDefinitions.Add(new() { Width = new(38) }); chart.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        double[] amounts = Enumerable.Range(0, 7).Select(index => transactions.Where(tx => tx.Amount < 0 && tx.CreatedAt.LocalDateTime.Date == DateTime.Today.AddDays(index - 6)).Sum(tx => -tx.Amount)).ToArray();
        double maximum = Math.Max(amounts.Max(), 1);
        Grid yAxis = new() { Margin = new(0, 0, 6, 20) };
        yAxis.Children.Add(new TextBlock { Text = maximum.ToString("0.##", CultureInfo.CurrentCulture), FontSize = 10, VerticalAlignment = VerticalAlignment.Top });
        yAxis.Children.Add(new TextBlock { Text = (maximum / 2).ToString("0.##", CultureInfo.CurrentCulture), FontSize = 10, VerticalAlignment = VerticalAlignment.Center });
        yAxis.Children.Add(new TextBlock { Text = "0", FontSize = 10, VerticalAlignment = VerticalAlignment.Bottom }); chart.Children.Add(yAxis);
        Grid plot = new(); Grid.SetColumn(plot, 1); chart.Children.Add(plot);
        Grid lines = new() { Margin = new(0, 0, 0, 20), RowDefinitions = { new() { Height = new(1, GridUnitType.Star) }, new() { Height = new(1, GridUnitType.Star) } } };
        for (int lineIndex = 0; lineIndex < 3; lineIndex++)
        {
            Border line = new() { Style = (Style)Application.Current.Resources["SettingsFormSeparatorStyle"], Margin = new(0), VerticalAlignment = lineIndex == 2 ? VerticalAlignment.Bottom : VerticalAlignment.Top };
            Grid.SetRow(line, Math.Min(lineIndex, 1)); lines.Children.Add(line);
        }
        plot.Children.Add(lines); Grid bars = new() { ColumnSpacing = 8 };
        for (int index = 0; index < 7; index++)
        {
            bars.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
            Grid column = new() { RowDefinitions = { new() { Height = new(1, GridUnitType.Star) }, new() { Height = new(20) } } };
            Rectangle bar = new() { Height = amounts[index] / maximum * 100, MaxWidth = 40, RadiusX = 4, RadiusY = 4, VerticalAlignment = VerticalAlignment.Bottom, Fill = (Brush)Application.Current.Resources["AIUsageGradientBrush"] };
            DateTime day = DateTime.Today.AddDays(index - 6);
            AutomationProperties.SetName(bar, AppText.Format("YyyyMMDdCredits_a73646a", day, amounts[index])); ToolTipService.SetToolTip(bar, $"{day:d}: {amounts[index]:0.##}"); column.Children.Add(bar);
            TextBlock label = new() { Text = day.ToString("ddd", CultureInfo.CurrentCulture), FontSize = 10, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom };
            Grid.SetRow(label, 1); column.Children.Add(label); Grid.SetColumn(column, index); bars.Children.Add(column);
        }
        plot.Children.Add(bars);
    }
    private void RenderActivity()
    {
        activity.Clear();
        if (transactions.Count == 0) { activity.Add(SettingsFormLayout.Row(IsComplete ? AppText.Get("NoActivityYet_a288d2d") : AppText.Get("Loading_ba3bbbe"))); return; }
        if (grouping.SelectedIndex == 0)
        {
            activity.Add(SettingsFormLayout.Row(AppText.Format("ShowingOfTransactions_e65de74", Math.Min(shown, transactions.Count), totalCount)));
            foreach (var tx in transactions.Take(shown))
            {
                TextBlock amount = SettingsFormLayout.Text(tx.Amount.ToString("+0.##;-0.##;0", CultureInfo.CurrentCulture), tx.Amount >= 0 ? "SettingsSuccessValueStyle" : "SettingsCardValueStyle");
                activity.Add(SettingsFormLayout.Row(tx.Title, tx.CreatedAt.ToLocalTime().ToString("g", CultureInfo.CurrentCulture), amount,
                    detailAccessory: tx.Type == "consume" && tx.HasFileContext ? FileContext(tx.FileLabel) : null));
            }
            if (shown < transactions.Count)
            {
                Button more = new() { Content = AppText.Get("LoadMore_ac8991e"), HorizontalAlignment = HorizontalAlignment.Center };
                more.Click += (_, _) => { shown += 20; RenderActivity(); }; activity.Add(more);
            }
        }
        else
        {
            if (!IsComplete) { activity.Add(SettingsFormLayout.Row(AppText.Get("LoadingFullHistory_75ad221"))); return; }
            var groups = transactions.Where(tx => tx.Type == "consume").GroupBy(tx => tx.FileLabel)
                .OrderByDescending(group => group.Any(tx => tx.HasFileContext)).ThenByDescending(group => group.Max(tx => tx.CreatedAt)).ThenBy(group => group.Key, StringComparer.CurrentCultureIgnoreCase);
            bool any = false;
            foreach (var group in groups)
            {
                any = true; activity.Add(SettingsFormLayout.Row(group.Key, AppText.Format("Requests_26f9894", group.Count()), SettingsFormLayout.Text(AppText.Format("Credits_b42c3f6", group.Where(tx => tx.Amount < 0).Sum(tx => -tx.Amount)), "SettingsCardValueStyle"), group.Any(tx => tx.HasFileContext) ? "\uE8A5" : "\uE8B7"));
            }
            if (!any) activity.Add(SettingsFormLayout.Row(AppText.Get("NoActivityYet_a288d2d")));
        }
    }
    private static StackPanel FileContext(string name)
    {
        StackPanel label = new() { Orientation = Orientation.Horizontal, Spacing = 4 };
        label.Children.Add(new FontIcon { Glyph = "\uE8A5", FontSize = 11, Style = (Style)Application.Current.Resources["SettingsSecondaryIconStyle"], Width = 14 });
        label.Children.Add(SettingsFormLayout.Text(name)); return label;
    }
}
