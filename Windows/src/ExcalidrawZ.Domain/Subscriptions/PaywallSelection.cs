namespace ExcalidrawZ.Domain.Subscriptions;

public enum PaywallBillingPeriod { Monthly, Yearly }
public enum PaywallMaxTier { Standard, Expanded }

public sealed record PaywallPlan(
    SubscriptionPlan Plan, string ProductId, string Title, string Description,
    decimal MonthlyReferencePrice, decimal YearlyReferencePrice, int MonthlyAiCredits)
{
    public string ProductIdFor(PaywallBillingPeriod period) =>
        period == PaywallBillingPeriod.Yearly ? ProductId + "_yearly" : ProductId;

    public decimal MonthlyEquivalent(PaywallBillingPeriod period) =>
        period == PaywallBillingPeriod.Yearly ? YearlyReferencePrice / 12 : MonthlyReferencePrice;
}

public sealed record PaywallFeature(string Id, string Title, string Description);

/// <summary>Plan comparison and selection; browsing plans never grants an entitlement.</summary>
public sealed class PaywallSelection
{
    private static readonly PaywallPlan Starter = new(SubscriptionPlan.Starter, "plan.starter", "Starter",
        "Unlimited collaboration and all core premium features.", 2.99m, 29.99m, 0);
    private static readonly PaywallPlan Pro = new(SubscriptionPlan.Pro, "plan.pro", "Pro",
        "Everything in Starter, plus monthly AI credits for regular AI work.", 9.99m, 99.99m, 500);
    private static readonly PaywallPlan Max = new(SubscriptionPlan.Max, "plan.max_3x", "Max",
        "For heavier AI usage and larger collaborative work.", 29.99m, 299.99m, 1800);
    private static readonly PaywallPlan Max10x = new(SubscriptionPlan.Max10x, "plan.max_10x", "Max 10x",
        "For the highest AI usage tier.", 99.99m, 999.99m, 5400);

    public PaywallSelection(SubscriptionPlan currentPlan = SubscriptionPlan.Free)
    {
        CurrentPlan = Enum.IsDefined(currentPlan) ? currentPlan : SubscriptionPlan.Free;
        SelectPlan(CurrentPlan == SubscriptionPlan.Free ? SubscriptionPlan.Pro : CurrentPlan);
    }

    public SubscriptionPlan CurrentPlan { get; }
    public SubscriptionPlan SelectedPlan { get; private set; }
    public PaywallBillingPeriod BillingPeriod { get; private set; }
    public PaywallMaxTier MaxTier { get; private set; }
    public PaywallPlan Selected => GetPlan(SelectedPlan);
    public SubscriptionPlan BaselinePlan => (SubscriptionPlan)Math.Min((int)CurrentPlan, (int)SelectedPlan);
    public SubscriptionPlan SupplementPlan => (SubscriptionPlan)Math.Max((int)CurrentPlan, (int)SelectedPlan);
    public IReadOnlyList<PaywallFeature> BaselineFeatures => FeaturesFor(BaselinePlan);
    public IReadOnlyList<PaywallFeature> SupplementFeatures => FeaturesFor(SupplementPlan)
        .Where(feature => !BaselineFeatures.Any(baseline => baseline.Id == feature.Id)).ToArray();

    public void SelectPlan(SubscriptionPlan plan)
    {
        _ = GetPlan(plan);
        SelectedPlan = plan;
        if (plan == SubscriptionPlan.Max) MaxTier = PaywallMaxTier.Standard;
        else if (plan == SubscriptionPlan.Max10x) MaxTier = PaywallMaxTier.Expanded;
    }

    public void SetBillingPeriod(PaywallBillingPeriod period)
    {
        if (!Enum.IsDefined(period)) throw new ArgumentOutOfRangeException(nameof(period));
        BillingPeriod = period;
    }

    public void SelectMaxTier(PaywallMaxTier tier)
    {
        if (!Enum.IsDefined(tier)) throw new ArgumentOutOfRangeException(nameof(tier));
        SelectPlan(tier == PaywallMaxTier.Expanded ? SubscriptionPlan.Max10x : SubscriptionPlan.Max);
    }

    public PaywallPlan PlanForCard(SubscriptionPlan card) => GetPlan(
        card == SubscriptionPlan.Max && MaxTier == PaywallMaxTier.Expanded ? SubscriptionPlan.Max10x : card);

    public bool IsCardSelected(SubscriptionPlan card) => card == SubscriptionPlan.Max
        ? SelectedPlan is SubscriptionPlan.Max or SubscriptionPlan.Max10x : SelectedPlan == card;

    public bool IsCurrentCard(SubscriptionPlan card) => card == SubscriptionPlan.Max
        ? CurrentPlan is SubscriptionPlan.Max or SubscriptionPlan.Max10x : CurrentPlan == card;

    public static PaywallPlan GetPlan(SubscriptionPlan plan) => plan switch
    {
        SubscriptionPlan.Starter => Starter,
        SubscriptionPlan.Pro => Pro,
        SubscriptionPlan.Max => Max,
        SubscriptionPlan.Max10x => Max10x,
        _ => throw new ArgumentOutOfRangeException(nameof(plan)),
    };

    public static IReadOnlyList<PaywallFeature> FeaturesFor(SubscriptionPlan plan)
    {
        if (plan == SubscriptionPlan.Free) return [];
        PaywallPlan item = GetPlan(plan);
        List<PaywallFeature> features =
        [
            new("collaboration", "Unlimited collaboration tools", "Open up the collaboration workspace without room limits."),
            new("presentation", "Canvas presentations", "Arrange canvas frames into slides and present them with custom transitions."),
        ];
        if (item.MonthlyAiCredits > 0)
            features.Add(new($"ai-{item.MonthlyAiCredits}", $"{item.MonthlyAiCredits:N0} AI credits / month",
                plan == SubscriptionPlan.Pro ? "Enough room for regular AI-assisted editing and generation." :
                "More headroom for heavier generation, iteration, and AI workflows."));
        if (plan is SubscriptionPlan.Max or SubscriptionPlan.Max10x)
            features.Add(new("extra-high", "Extra High model capability", "Use the highest reasoning model mode for demanding AI work."));
        return features;
    }
}
