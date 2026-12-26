using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace ExcalidrawZ.App.Views;

public sealed partial class AIUsageGauge : UserControl
{
    public AIUsageGauge() => InitializeComponent();
    internal void SetCredits(double balance, double? quota, double purchased)
    {
        balance = Math.Max(0, balance);
        double total = quota is { } amount ? Math.Max(1, Math.Max(balance, amount + Math.Max(purchased, 0))) : Math.Max(balance, 1);
        double fraction = Math.Clamp(balance / total, 0, 1);
        PercentageLabel.Text = fraction.ToString("P0", CultureInfo.CurrentCulture); RemainingLabel.Text = balance.ToString("#,0.##", CultureInfo.CurrentCulture) + AppText.Get("Left_bce319c");
        AutomationProperties.SetName(this, AppText.Format("AICreditsRemaining_57cb432", PercentageLabel.Text, RemainingLabel.Text));
        double angle = Math.PI + Math.PI * fraction;
        PathFigure figure = new() { StartPoint = new(8, 88) };
        figure.Segments.Add(new ArcSegment { Point = new(88 + 80 * Math.Cos(angle), 88 + 80 * Math.Sin(angle)), Size = new Size(80, 80), SweepDirection = SweepDirection.Clockwise });
        RemainingArc.Data = new PathGeometry { Figures = { figure } }; RemainingArc.Visibility = fraction > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}
