using AutomationPortal.App.Dialogs;
using AutomationPortal.App.Logic;
using Xunit;

namespace AutomationPortal.App.Tests;

public sealed class PlanSettingsStateModelTests
{
    [Fact]
    public void Hidden_WhenAddOnsNotSold_HidesCardAndDisablesAllControls()
    {
        var view = PlanSettingsStateModel.Evaluate(new PlanSettingsInput(
            SellsAddOns: false,
            Tier: Tier.Pro,
            TrialDaysLeft: null,
            ShortcutCap: null,
            ShortcutCount: 10,
            CanStartTrial: false,
            Offers: Array.Empty<StoreOffer>()));

        Assert.Equal(PlanSettingsState.Hidden, view.State);
        Assert.False(view.IsVisible);
        Assert.Equal("", view.StatusLine);
        Assert.Equal("", view.YouHaveLine);
        Assert.False(view.ShowOverCap);
        Assert.False(view.ShowTrialAction);
        Assert.False(view.CanStartTrialAction);
        Assert.Empty(view.OfferItems);
        Assert.False(view.ShowOffersSection);
        Assert.False(view.CanRestore);
        Assert.False(view.ShowCatalogBanner);
        Assert.False(view.ShowFeedbackLine);
        Assert.Equal(PlanSettingsPrimaryAction.None, view.PrimaryAction);
        Assert.Null(view.PrimaryOffer);
    }

    [Fact]
    public void FreeWithTrialAvailable_UsesStartTrialAsPrimaryAction()
    {
        var view = PlanSettingsStateModel.Evaluate(new PlanSettingsInput(
            SellsAddOns: true,
            Tier: Tier.Free,
            TrialDaysLeft: null,
            ShortcutCap: TierRules.FreeShortcuts,
            ShortcutCount: 2,
            CanStartTrial: true,
            Offers: new[] { StoreOffer.Plus, StoreOffer.Pro },
            PriceOf: offer => offer == StoreOffer.Plus ? "$6.99" : "$14.99"));

        Assert.Equal(PlanSettingsState.FreeWithTrialAvailable, view.State);
        Assert.True(view.IsVisible);
        Assert.Equal(PlanText.YouHave(Tier.Free), view.YouHaveLine);
        Assert.Equal(view.YouHaveLine, view.StatusLine);
        Assert.False(view.ShowOverCap);
        Assert.True(view.ShowTrialAction);
        Assert.True(view.CanStartTrialAction);
        Assert.True(view.ShowOffersSection);
        Assert.True(view.CanRestore);
        Assert.Equal(PlanSettingsPrimaryAction.StartTrial, view.PrimaryAction);
        Assert.Null(view.PrimaryOffer);

        Assert.Equal(2, view.OfferItems.Count);
        Assert.Equal(StoreOffer.Plus, view.OfferItems[0].Offer);
        Assert.False(view.OfferItems[0].IsPrimaryAppearance);
        Assert.Contains("$6.99", view.OfferItems[0].BuyLabel);
        Assert.True(view.OfferItems[0].IsEnabled);

        Assert.Equal(StoreOffer.Pro, view.OfferItems[1].Offer);
        Assert.True(view.OfferItems[1].IsPrimaryAppearance);
        Assert.Contains("$14.99", view.OfferItems[1].BuyLabel);
        Assert.True(view.OfferItems[1].IsEnabled);
    }

    [Fact]
    public void Free_WithoutTrial_UsesProOfferAsPrimaryAction()
    {
        var view = PlanSettingsStateModel.Evaluate(new PlanSettingsInput(
            SellsAddOns: true,
            Tier: Tier.Free,
            TrialDaysLeft: null,
            ShortcutCap: TierRules.FreeShortcuts,
            ShortcutCount: TierRules.FreeShortcuts,
            CanStartTrial: false,
            Offers: new[] { StoreOffer.Plus, StoreOffer.Pro }));

        Assert.Equal(PlanSettingsState.Free, view.State);
        Assert.False(view.ShowTrialAction);
        Assert.False(view.CanStartTrialAction);
        Assert.False(view.ShowOverCap);
        Assert.Equal(PlanSettingsPrimaryAction.BuyOffer, view.PrimaryAction);
        Assert.Equal(StoreOffer.Pro, view.PrimaryOffer);
    }

    [Fact]
    public void PlusOwned_OffersProUpgradeAsPrimaryAction()
    {
        var view = PlanSettingsStateModel.Evaluate(new PlanSettingsInput(
            SellsAddOns: true,
            Tier: Tier.Plus,
            TrialDaysLeft: null,
            ShortcutCap: TierRules.PlusShortcuts,
            ShortcutCount: 12,
            CanStartTrial: false,
            Offers: new[] { StoreOffer.ProUpgrade },
            PriceOf: _ => "$8.00"));

        Assert.Equal(PlanSettingsState.PlusOwned, view.State);
        Assert.Equal(PlanText.YouHave(Tier.Plus), view.StatusLine);
        Assert.Equal(PlanSettingsPrimaryAction.BuyOffer, view.PrimaryAction);
        Assert.Equal(StoreOffer.ProUpgrade, view.PrimaryOffer);
        Assert.Single(view.OfferItems);
        Assert.True(view.OfferItems[0].IsPrimaryAppearance);
        Assert.Contains("$8.00", view.OfferItems[0].BuyLabel);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    public void ProTrialActive_AppendsTrialChipToStatusLine(int daysLeft)
    {
        var view = PlanSettingsStateModel.Evaluate(new PlanSettingsInput(
            SellsAddOns: true,
            Tier: Tier.Pro,
            TrialDaysLeft: daysLeft,
            ShortcutCap: null,
            ShortcutCount: 25,
            CanStartTrial: false,
            Offers: new[] { StoreOffer.Plus, StoreOffer.Pro }));

        Assert.Equal(PlanSettingsState.ProTrialActive, view.State);
        Assert.Contains(PlanText.YouHave(Tier.Pro), view.YouHaveLine);
        Assert.Contains(PlanText.TrialLine(daysLeft), view.YouHaveLine);
        Assert.Equal(view.YouHaveLine, view.StatusLine);
        Assert.Equal(PlanSettingsPrimaryAction.BuyOffer, view.PrimaryAction);
        Assert.Equal(StoreOffer.Pro, view.PrimaryOffer);
    }

    [Fact]
    public void ProOwned_HidesOffersAndUsesRestoreAsPrimaryAction()
    {
        var view = PlanSettingsStateModel.Evaluate(new PlanSettingsInput(
            SellsAddOns: true,
            Tier: Tier.Pro,
            TrialDaysLeft: null,
            ShortcutCap: null,
            ShortcutCount: 100,
            CanStartTrial: false,
            Offers: Array.Empty<StoreOffer>()));

        Assert.Equal(PlanSettingsState.ProOwned, view.State);
        Assert.Equal(PlanText.YouHave(Tier.Pro), view.StatusLine);
        Assert.False(view.ShowOffersSection);
        Assert.Empty(view.OfferItems);
        Assert.True(view.CanRestore);
        Assert.Equal(PlanSettingsPrimaryAction.RestorePurchases, view.PrimaryAction);
        Assert.Null(view.PrimaryOffer);
    }

    [Fact]
    public void Buying_DisablesAllActionsAndShowsOpeningStoreStatus()
    {
        var view = PlanSettingsStateModel.Evaluate(new PlanSettingsInput(
            SellsAddOns: true,
            Tier: Tier.Free,
            TrialDaysLeft: null,
            ShortcutCap: TierRules.FreeShortcuts,
            ShortcutCount: 3,
            CanStartTrial: true,
            Offers: new[] { StoreOffer.Plus, StoreOffer.Pro },
            Busy: PlanSettingsBusyKind.Buying,
            CatalogUnavailable: true,
            FeedbackMessage: "stale"));

        Assert.Equal(PlanSettingsState.Buying, view.State);
        Assert.Equal(Strings.Get("Plan_OpeningStore"), view.StatusLine);
        Assert.Equal(Strings.Get("Plan_OpeningStore"), view.FeedbackLine);
        Assert.True(view.ShowFeedbackLine);
        Assert.False(view.ShowCatalogBanner);
        Assert.False(view.CanStartTrialAction);
        Assert.False(view.CanRestore);
        Assert.All(view.OfferItems, item => Assert.False(item.IsEnabled));
        Assert.Equal(PlanSettingsPrimaryAction.None, view.PrimaryAction);
        Assert.Null(view.PrimaryOffer);
    }

    [Fact]
    public void Restoring_DisablesAllActionsAndShowsCheckingStatus()
    {
        var view = PlanSettingsStateModel.Evaluate(new PlanSettingsInput(
            SellsAddOns: true,
            Tier: Tier.Plus,
            TrialDaysLeft: null,
            ShortcutCap: TierRules.PlusShortcuts,
            ShortcutCount: 8,
            CanStartTrial: false,
            Offers: new[] { StoreOffer.ProUpgrade },
            Busy: PlanSettingsBusyKind.Restoring));

        Assert.Equal(PlanSettingsState.Restoring, view.State);
        Assert.Equal(Strings.Get("Plan_Checking"), view.StatusLine);
        Assert.Equal(Strings.Get("Plan_Checking"), view.FeedbackLine);
        Assert.True(view.ShowFeedbackLine);
        Assert.False(view.CanRestore);
        Assert.All(view.OfferItems, item => Assert.False(item.IsEnabled));
        Assert.Equal(PlanSettingsPrimaryAction.None, view.PrimaryAction);
    }

    [Fact]
    public void CatalogUnavailable_ShowsBannerAndClearsFeedbackLine()
    {
        var view = PlanSettingsStateModel.Evaluate(new PlanSettingsInput(
            SellsAddOns: true,
            Tier: Tier.Free,
            TrialDaysLeft: null,
            ShortcutCap: TierRules.FreeShortcuts,
            ShortcutCount: 1,
            CanStartTrial: false,
            Offers: new[] { StoreOffer.Plus, StoreOffer.Pro },
            CatalogUnavailable: true,
            FeedbackMessage: "Previous status"));

        Assert.Equal(PlanSettingsState.CatalogUnavailable, view.State);
        Assert.Equal(Strings.Get("Plan_CatalogUnavailable"), view.StatusLine);
        Assert.True(view.ShowCatalogBanner);
        Assert.Equal(Strings.Get("Plan_CatalogUnavailable"), view.CatalogBannerMessage);
        Assert.False(view.ShowFeedbackLine);
        Assert.Null(view.FeedbackLine);
        Assert.True(view.CanRestore);
    }

    [Fact]
    public void OverCap_WhenShortcutCountExceedsCap_ShowsFormattedWarning()
    {
        var overCount = TierRules.FreeShortcuts + 3;
        var view = PlanSettingsStateModel.Evaluate(new PlanSettingsInput(
            SellsAddOns: true,
            Tier: Tier.Free,
            TrialDaysLeft: null,
            ShortcutCap: TierRules.FreeShortcuts,
            ShortcutCount: overCount,
            CanStartTrial: false,
            Offers: new[] { StoreOffer.Plus, StoreOffer.Pro },
            FeedbackMessage: "Restored."));

        Assert.True(view.ShowOverCap);
        Assert.Equal(Strings.Format("Plan_OverCap", overCount), view.OverCapLine);
        Assert.True(view.ShowFeedbackLine);
        Assert.Equal("Restored.", view.FeedbackLine);
    }

    [Fact]
    public void DistinctStates_ProduceDistinctHonestStatusLines()
    {
        var buying = PlanSettingsStateModel.Evaluate(new PlanSettingsInput(
            true, Tier.Free, null, null, 0, false, Array.Empty<StoreOffer>(), Busy: PlanSettingsBusyKind.Buying));
        var restoring = PlanSettingsStateModel.Evaluate(new PlanSettingsInput(
            true, Tier.Free, null, null, 0, false, Array.Empty<StoreOffer>(), Busy: PlanSettingsBusyKind.Restoring));
        var unavailable = PlanSettingsStateModel.Evaluate(new PlanSettingsInput(
            true, Tier.Free, null, null, 0, false, Array.Empty<StoreOffer>(), CatalogUnavailable: true));
        var free = PlanSettingsStateModel.Evaluate(new PlanSettingsInput(
            true, Tier.Free, null, null, 0, false, Array.Empty<StoreOffer>()));
        var plus = PlanSettingsStateModel.Evaluate(new PlanSettingsInput(
            true, Tier.Plus, null, null, 0, false, Array.Empty<StoreOffer>()));
        var pro = PlanSettingsStateModel.Evaluate(new PlanSettingsInput(
            true, Tier.Pro, null, null, 0, false, Array.Empty<StoreOffer>()));

        var lines = new[] { buying.StatusLine, restoring.StatusLine, unavailable.StatusLine, free.StatusLine, plus.StatusLine, pro.StatusLine };
        Assert.Equal(lines.Length, lines.Distinct(StringComparer.Ordinal).Count());
    }
}
