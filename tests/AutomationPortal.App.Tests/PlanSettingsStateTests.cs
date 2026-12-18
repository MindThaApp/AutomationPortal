using AutomationPortal.App.Logic;
using Xunit;

namespace AutomationPortal.App.Tests;

public class PlanSettingsStateTests
{
    [Fact]
    public void UnpackagedBuild_HidesCardAndDisablesControls()
    {
        var state = PlanSettingsState.Evaluate(new PlanSettingsInput(
            SellsAddOns: false,
            Tier: Tier.Pro,
            TrialDaysLeft: null,
            ShortcutCap: null,
            ShortcutCount: 10,
            CanStartTrial: false,
            Offers: Array.Empty<StoreOffer>()));

        Assert.Equal(PlanSettingsPhase.Hidden, state.Phase);
        Assert.False(state.IsVisible);
        Assert.False(state.IsBusy);
        Assert.False(state.ShowStartTrial);
        Assert.Empty(state.OfferButtons);
        Assert.False(state.RestoreEnabled);
        Assert.False(state.ShowCatalogBanner);
        Assert.Null(state.StatusMessage);
    }

    [Fact]
    public void FreeWithTrial_HasSinglePrimaryActionOnTrialButton()
    {
        var state = PlanSettingsState.Evaluate(new PlanSettingsInput(
            SellsAddOns: true,
            Tier: Tier.Free,
            TrialDaysLeft: null,
            ShortcutCap: TierRules.FreeShortcuts,
            ShortcutCount: 3,
            CanStartTrial: true,
            Offers: new[] { StoreOffer.Plus, StoreOffer.Pro }));

        Assert.Equal(PlanSettingsPhase.Idle, state.Phase);
        Assert.True(state.IsVisible);
        Assert.False(state.ShowOverCap);
        Assert.True(state.ShowStartTrial);
        Assert.True(state.StartTrialIsPrimary);
        Assert.True(state.StartTrialEnabled);
        Assert.Equal(2, state.OfferButtons.Count);
        Assert.All(state.OfferButtons, b =>
        {
            Assert.False(b.IsPrimary);
            Assert.True(b.IsEnabled);
            Assert.Null(b.DisabledReasonKey);
        });
        Assert.True(state.RestoreEnabled);
    }

    [Fact]
    public void FreeWithoutTrial_PromotesProAsSinglePrimaryAndShowsOverCap()
    {
        var state = PlanSettingsState.Evaluate(new PlanSettingsInput(
            SellsAddOns: true,
            Tier: Tier.Free,
            TrialDaysLeft: null,
            ShortcutCap: TierRules.FreeShortcuts,
            ShortcutCount: 9,
            CanStartTrial: false,
            Offers: new[] { StoreOffer.Plus, StoreOffer.Pro }));

        Assert.Equal(PlanSettingsPhase.Idle, state.Phase);
        Assert.True(state.ShowOverCap);
        Assert.False(state.ShowStartTrial);
        Assert.Single(state.OfferButtons, b => b.IsPrimary);
        Assert.True(state.OfferButtons.Single(b => b.Offer == StoreOffer.Pro).IsPrimary);
        Assert.False(state.OfferButtons.Single(b => b.Offer == StoreOffer.Plus).IsPrimary);
    }

    [Fact]
    public void PlusTier_SingleUpgradeOfferIsPrimary()
    {
        var state = PlanSettingsState.Evaluate(new PlanSettingsInput(
            SellsAddOns: true,
            Tier: Tier.Plus,
            TrialDaysLeft: null,
            ShortcutCap: TierRules.PlusShortcuts,
            ShortcutCount: 12,
            CanStartTrial: false,
            Offers: new[] { StoreOffer.ProUpgrade }));

        var btn = Assert.Single(state.OfferButtons);
        Assert.Equal(StoreOffer.ProUpgrade, btn.Offer);
        Assert.True(btn.IsPrimary);
        Assert.True(btn.IsEnabled);
    }

    [Fact]
    public void ProTier_ShowsNoOffersAndKeepsRestoreEnabled()
    {
        var state = PlanSettingsState.Evaluate(new PlanSettingsInput(
            SellsAddOns: true,
            Tier: Tier.Pro,
            TrialDaysLeft: null,
            ShortcutCap: null,
            ShortcutCount: 40,
            CanStartTrial: false,
            Offers: Array.Empty<StoreOffer>()));

        Assert.Equal(PlanSettingsPhase.Idle, state.Phase);
        Assert.False(state.ShowOverCap);
        Assert.False(state.ShowStartTrial);
        Assert.Empty(state.OfferButtons);
        Assert.True(state.RestoreEnabled);
    }

    [Theory]
    [InlineData(PlanSettingsPhase.OpeningStore, "Plan_OpeningStore")]
    [InlineData(PlanSettingsPhase.CheckingPurchases, "Plan_Checking")]
    public void BusyPhases_DisableAllButtonsWithDistinctReasonKey(PlanSettingsPhase phase, string expectedReasonKey)
    {
        var state = PlanSettingsState.Evaluate(new PlanSettingsInput(
            SellsAddOns: true,
            Tier: Tier.Free,
            TrialDaysLeft: null,
            ShortcutCap: TierRules.FreeShortcuts,
            ShortcutCount: 2,
            CanStartTrial: true,
            Offers: new[] { StoreOffer.Plus, StoreOffer.Pro },
            ActivityPhase: phase));

        Assert.Equal(phase, state.Phase);
        Assert.True(state.IsBusy);
        Assert.Equal(expectedReasonKey, state.BusyReasonKey);
        Assert.False(state.StartTrialEnabled);
        Assert.False(state.RestoreEnabled);
        Assert.All(state.OfferButtons, b =>
        {
            Assert.False(b.IsEnabled);
            Assert.Equal(expectedReasonKey, b.DisabledReasonKey);
        });
    }

    [Fact]
    public void CatalogUnavailable_ShowsBannerAndLeavesControlsEnabledForRetry()
    {
        var state = PlanSettingsState.Evaluate(new PlanSettingsInput(
            SellsAddOns: true,
            Tier: Tier.Free,
            TrialDaysLeft: null,
            ShortcutCap: TierRules.FreeShortcuts,
            ShortcutCount: 2,
            CanStartTrial: false,
            Offers: new[] { StoreOffer.Plus, StoreOffer.Pro },
            ActivityPhase: PlanSettingsPhase.CatalogUnavailable));

        Assert.Equal(PlanSettingsPhase.CatalogUnavailable, state.Phase);
        Assert.True(state.ShowCatalogBanner);
        Assert.Null(state.StatusMessage);
        Assert.False(state.IsBusy);
        Assert.True(state.RestoreEnabled);
        Assert.All(state.OfferButtons, b => Assert.True(b.IsEnabled));
    }

    [Fact]
    public void StatusMessage_EmptyFallsBackToIdle_NonEmptyDisplaysMessage()
    {
        var empty = PlanSettingsState.Evaluate(new PlanSettingsInput(
            SellsAddOns: true,
            Tier: Tier.Pro,
            TrialDaysLeft: null,
            ShortcutCap: null,
            ShortcutCount: 1,
            CanStartTrial: false,
            Offers: Array.Empty<StoreOffer>(),
            ActivityPhase: PlanSettingsPhase.StatusMessage,
            Message: "   "));

        Assert.Equal(PlanSettingsPhase.Idle, empty.Phase);
        Assert.Null(empty.StatusMessage);

        var shown = PlanSettingsState.Evaluate(new PlanSettingsInput(
            SellsAddOns: true,
            Tier: Tier.Pro,
            TrialDaysLeft: null,
            ShortcutCap: null,
            ShortcutCount: 1,
            CanStartTrial: false,
            Offers: Array.Empty<StoreOffer>(),
            ActivityPhase: PlanSettingsPhase.StatusMessage,
            Message: "Purchases are up to date."));

        Assert.Equal(PlanSettingsPhase.StatusMessage, shown.Phase);
        Assert.Equal("Purchases are up to date.", shown.StatusMessage);
        Assert.False(shown.ShowCatalogBanner);
    }
}
