using ExcalidrawZ.Domain.Subscriptions;

namespace ExcalidrawZ.Domain.Tests;

[TestClass]
public sealed class PaywallSelectionTests
{
    [TestMethod]
    public void FreeStartsWithRecommendedProAndMonthlyBilling()
    {
        PaywallSelection selection = new();
        Assert.AreEqual(SubscriptionPlan.Pro, selection.SelectedPlan);
        Assert.AreEqual(PaywallBillingPeriod.Monthly, selection.BillingPeriod);
        Assert.AreEqual(9.99m, selection.Selected.MonthlyEquivalent(selection.BillingPeriod));
        Assert.AreEqual(0, selection.BaselineFeatures.Count);
        Assert.AreEqual(3, selection.SupplementFeatures.Count);
    }

    [TestMethod]
    public void AnnualPricesUseTheAnnualTotalDividedByTwelveWithoutChangingThePlanOrCredits()
    {
        PaywallSelection selection = new();
        selection.SetBillingPeriod(PaywallBillingPeriod.Yearly);
        Assert.AreEqual(99.99m / 12, selection.Selected.MonthlyEquivalent(selection.BillingPeriod));
        Assert.AreEqual("plan.pro_yearly", selection.Selected.ProductIdFor(selection.BillingPeriod));
        Assert.AreEqual(500, selection.Selected.MonthlyAiCredits);
        Assert.AreEqual(SubscriptionPlan.Pro, selection.SelectedPlan);
    }

    [TestMethod]
    public void MaxTierSelectionKeepsProductPriceCreditsAndComparisonInSync()
    {
        PaywallSelection selection = new();
        selection.SelectMaxTier(PaywallMaxTier.Expanded);
        Assert.AreEqual(SubscriptionPlan.Max10x, selection.SelectedPlan);
        Assert.IsTrue(selection.IsCardSelected(SubscriptionPlan.Max));
        Assert.AreEqual(5400, selection.Selected.MonthlyAiCredits);
        Assert.AreEqual(99.99m, selection.Selected.MonthlyReferencePrice);
        Assert.AreEqual("plan.max_10x_yearly", selection.Selected.ProductIdFor(PaywallBillingPeriod.Yearly));
        Assert.IsTrue(selection.SupplementFeatures.Any(feature => feature.Id == "ai-5400"));
        selection.SelectPlan(SubscriptionPlan.Starter);
        Assert.AreEqual(SubscriptionPlan.Max10x, selection.PlanForCard(SubscriptionPlan.Max).Plan);
        selection.SelectMaxTier(PaywallMaxTier.Standard);
        Assert.AreEqual(SubscriptionPlan.Max, selection.SelectedPlan);
        Assert.AreEqual(1800, selection.Selected.MonthlyAiCredits);
    }

    [TestMethod]
    public void ComparisonShowsOnlyTheAdditionalEntitlementsForAnUpgrade()
    {
        PaywallSelection selection = new(SubscriptionPlan.Pro);
        Assert.AreEqual(SubscriptionPlan.Pro, selection.SelectedPlan);
        Assert.AreEqual(0, selection.SupplementFeatures.Count);
        selection.SelectMaxTier(PaywallMaxTier.Standard);
        Assert.AreEqual(3, selection.BaselineFeatures.Count);
        Assert.AreEqual(2, selection.SupplementFeatures.Count);
        Assert.IsTrue(selection.SupplementFeatures.Any(feature => feature.Id == "ai-1800"));
        Assert.IsTrue(selection.SupplementFeatures.Any(feature => feature.Id == "extra-high"));
    }

    [TestMethod]
    public void BrowsingALowerTierStillShowsTheBenefitsIncludedInTheCurrentPlan()
    {
        PaywallSelection selection = new(SubscriptionPlan.Max10x);
        selection.SelectPlan(SubscriptionPlan.Starter);
        Assert.AreEqual(2, selection.BaselineFeatures.Count);
        Assert.AreEqual(SubscriptionPlan.Max10x, selection.SupplementPlan);
        Assert.AreEqual(2, selection.SupplementFeatures.Count);
        Assert.IsTrue(selection.IsCurrentCard(SubscriptionPlan.Max));
        Assert.IsFalse(selection.IsCurrentCard(SubscriptionPlan.Starter));
    }

    [TestMethod]
    public void PlanBrowsingNeverChangesTheCurrentEntitlement()
    {
        SubscriptionEntitlements access = SubscriptionEntitlements.Free;
        PaywallSelection selection = new(access.Plan);
        selection.SelectMaxTier(PaywallMaxTier.Expanded);
        selection.SetBillingPeriod(PaywallBillingPeriod.Yearly);
        Assert.AreEqual(SubscriptionPlan.Free, selection.CurrentPlan);
        Assert.IsFalse(access.CanUsePresentation);
        Assert.AreEqual(1, access.CollaborationRoomLimit);
    }

    [TestMethod]
    public void UnknownCurrentPlanUsesFreeAndInvalidSelectionsAreRejected()
    {
        PaywallSelection selection = new((SubscriptionPlan)999);
        Assert.AreEqual(SubscriptionPlan.Free, selection.CurrentPlan);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => selection.SelectPlan(SubscriptionPlan.Free));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => selection.SetBillingPeriod((PaywallBillingPeriod)999));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => selection.SelectMaxTier((PaywallMaxTier)999));
    }
}
