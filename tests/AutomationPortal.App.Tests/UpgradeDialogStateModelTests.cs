using AutomationPortal.App.Dialogs;
using AutomationPortal.App.Logic;
using Xunit;

namespace AutomationPortal.App.Tests;

public class UpgradeDialogStateModelTests
{
    [Fact]
    public void Evaluate_ThrowsOnNullInput()
    {
        Assert.Throws<ArgumentNullException>(() => UpgradeDialogStateModel.Evaluate(null!));
    }

    [Fact]
    public void Unavailable_WhenAddOnsDisabled_CannotShow()
    {
        var view = UpgradeDialogStateModel.Evaluate(new UpgradeDialogInput(
            Reason: UpgradeReason.Shortcuts,
            SellsAddOns: false,
            Tier: Tier.Free,
            ShortcutCount: 10,
            CanStartTrial: true,
            OwnedPlus: false,
            OwnedProUpgrade: false,
            Offers: new[] { StoreOffer.Plus, StoreOffer.Pro }));

        Assert.Equal(UpgradeDialogState.Unavailable, view.State);
        Assert.False(view.CanShow);
        Assert.Equal(PlanText.YouHave(Tier.Free), view.StatusLine);
        Assert.Equal(Strings.Get("Plan_Close"), view.SecondaryButtonText);
        Assert.False(view.ShowTrialAction);
        Assert.False(view.CanStartTrialAction);
        Assert.False(view.ShowOffersSection);
        Assert.False(view.AreOffersEnabled);
        Assert.Empty(view.OfferItems);
        Assert.Equal(UpgradeDialogPrimaryAction.None, view.PrimaryAction);
        Assert.Null(view.PrimaryOffer);
    }

    [Fact]
    public void Unavailable_WhenNoTrialAndNoOffers_CannotShow()
    {
        var view = UpgradeDialogStateModel.Evaluate(new UpgradeDialogInput(
            Reason: UpgradeReason.Automations,
            SellsAddOns: true,
            Tier: Tier.Pro,
            ShortcutCount: 25,
            CanStartTrial: false,
            OwnedPlus: false,
            OwnedProUpgrade: false,
            Offers: Array.Empty<StoreOffer>()));

        Assert.Equal(UpgradeDialogState.Unavailable, view.State);
        Assert.False(view.CanShow);
        Assert.Equal(PlanText.YouHave(Tier.Pro), view.StatusLine);
        Assert.Equal(UpgradeDialogPrimaryAction.None, view.PrimaryAction);
    }

    [Fact]
    public void OffersWithTrial_ShowsTrialAsPrimaryActionAndFormatsOffers()
    {
        var view = UpgradeDialogStateModel.Evaluate(new UpgradeDialogInput(
            Reason: UpgradeReason.Shortcuts,
            SellsAddOns: true,
            Tier: Tier.Free,
            ShortcutCount: 10,
            CanStartTrial: true,
            OwnedPlus: false,
            OwnedProUpgrade: false,
            Offers: new[] { StoreOffer.Plus, StoreOffer.Pro },
            PriceOf: o => o == StoreOffer.Plus ? "$6.99" : "$14.99"));

        Assert.Equal(UpgradeDialogState.OffersWithTrial, view.State);
        Assert.True(view.CanShow);
        Assert.Equal(Strings.Get("Plan_ShortcutsTitle"), view.Title);
        Assert.Equal(Strings.Format("Plan_ShortcutsFree", TierRules.FreeShortcuts, 10, TierRules.PlusShortcuts), view.BodyMessage);
        Assert.Equal(Strings.Get("Trial_StartNote"), view.StatusLine);
        Assert.Equal(Strings.Get("Plan_NotNow"), view.SecondaryButtonText);
        Assert.True(view.ShowTrialAction);
        Assert.True(view.CanStartTrialAction);
        Assert.True(view.ShowOffersSection);
        Assert.True(view.AreOffersEnabled);
        Assert.False(view.ShowCatalogBanner);
        Assert.False(view.ShowFeedbackLine);
        Assert.Equal(UpgradeDialogPrimaryAction.StartTrial, view.PrimaryAction);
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
    public void OffersOnly_ForShortcutsOnPlus_UsesPlusBodyAndBuyOfferPrimaryAction()
    {
        var view = UpgradeDialogStateModel.Evaluate(new UpgradeDialogInput(
            Reason: UpgradeReason.Shortcuts,
            SellsAddOns: true,
            Tier: Tier.Plus,
            ShortcutCount: 30,
            CanStartTrial: false,
            OwnedPlus: true,
            OwnedProUpgrade: false,
            Offers: new[] { StoreOffer.ProUpgrade },
            PriceOf: _ => "$9.99"));

        Assert.Equal(UpgradeDialogState.OffersOnly, view.State);
        Assert.True(view.CanShow);
        Assert.Equal(Strings.Format("Plan_ShortcutsPlus", TierRules.PlusShortcuts, 30), view.BodyMessage);
        Assert.Equal(view.BodyMessage, view.StatusLine);
        Assert.False(view.ShowTrialAction);
        Assert.False(view.CanStartTrialAction);
        Assert.Equal(UpgradeDialogPrimaryAction.BuyOffer, view.PrimaryAction);
        Assert.Equal(StoreOffer.ProUpgrade, view.PrimaryOffer);
        Assert.Single(view.OfferItems);
        Assert.True(view.OfferItems[0].IsPrimaryAppearance);
    }

    [Fact]
    public void OffersOnly_ForAutomations_FiltersOutPlusUnlessProUpgradeOwnedWithoutPlus()
    {
        var filtered = UpgradeDialogStateModel.Evaluate(new UpgradeDialogInput(
            Reason: UpgradeReason.Automations,
            SellsAddOns: true,
            Tier: Tier.Free,
            ShortcutCount: 5,
            CanStartTrial: false,
            OwnedPlus: false,
            OwnedProUpgrade: false,
            Offers: new[] { StoreOffer.Plus, StoreOffer.Pro }));

        Assert.Equal(UpgradeDialogState.OffersOnly, filtered.State);
        Assert.Equal(Strings.Get("Plan_AutomationsTitle"), filtered.Title);
        Assert.Equal(Strings.Get("Plan_AutomationsBody"), filtered.BodyMessage);
        Assert.Single(filtered.OfferItems);
        Assert.Equal(StoreOffer.Pro, filtered.OfferItems[0].Offer);
        Assert.Equal(StoreOffer.Pro, filtered.PrimaryOffer);

        var keptPlus = UpgradeDialogStateModel.Evaluate(new UpgradeDialogInput(
            Reason: UpgradeReason.Automations,
            SellsAddOns: true,
            Tier: Tier.Free,
            ShortcutCount: 5,
            CanStartTrial: false,
            OwnedPlus: false,
            OwnedProUpgrade: true,
            Offers: new[] { StoreOffer.Plus, StoreOffer.Pro }));

        Assert.Equal(2, keptPlus.OfferItems.Count);
        Assert.Equal(StoreOffer.Plus, keptPlus.OfferItems[0].Offer);
        Assert.Equal(StoreOffer.Pro, keptPlus.OfferItems[1].Offer);
    }

    [Fact]
    public void Buying_DisablesAllControlsAndShowsOpeningStoreStatus()
    {
        var view = UpgradeDialogStateModel.Evaluate(new UpgradeDialogInput(
            Reason: UpgradeReason.Shortcuts,
            SellsAddOns: true,
            Tier: Tier.Free,
            ShortcutCount: 10,
            CanStartTrial: true,
            OwnedPlus: false,
            OwnedProUpgrade: false,
            Offers: new[] { StoreOffer.Plus, StoreOffer.Pro },
            IsBuying: true));

        Assert.Equal(UpgradeDialogState.Buying, view.State);
        Assert.Equal(Strings.Get("Plan_OpeningStore"), view.StatusLine);
        Assert.Equal(Strings.Get("Plan_OpeningStore"), view.FeedbackLine);
        Assert.True(view.ShowFeedbackLine);
        Assert.False(view.ShowCatalogBanner);
        Assert.True(view.ShowTrialAction);
        Assert.False(view.CanStartTrialAction);
        Assert.False(view.AreOffersEnabled);
        Assert.All(view.OfferItems, item => Assert.False(item.IsEnabled));
        Assert.Equal(UpgradeDialogPrimaryAction.None, view.PrimaryAction);
        Assert.Null(view.PrimaryOffer);
    }

    [Fact]
    public void CatalogUnavailable_ShowsBannerHidesFeedbackAndKeepsControlsEnabled()
    {
        var view = UpgradeDialogStateModel.Evaluate(new UpgradeDialogInput(
            Reason: UpgradeReason.Shortcuts,
            SellsAddOns: true,
            Tier: Tier.Free,
            ShortcutCount: 10,
            CanStartTrial: false,
            OwnedPlus: false,
            OwnedProUpgrade: false,
            Offers: new[] { StoreOffer.Pro },
            CatalogUnavailable: true,
            FeedbackMessage: "ignored"));

        Assert.Equal(UpgradeDialogState.CatalogUnavailable, view.State);
        Assert.True(view.ShowCatalogBanner);
        Assert.Equal(Strings.Get("Plan_CatalogUnavailable"), view.CatalogBannerMessage);
        Assert.Equal(Strings.Get("Plan_CatalogUnavailable"), view.StatusLine);
        Assert.False(view.ShowFeedbackLine);
        Assert.Null(view.FeedbackLine);
        Assert.True(view.AreOffersEnabled);
        Assert.Equal(UpgradeDialogPrimaryAction.BuyOffer, view.PrimaryAction);
        Assert.Equal(StoreOffer.Pro, view.PrimaryOffer);
    }

    [Fact]
    public void TrialStarted_SwitchesSecondaryButtonToCloseAndHidesTrialAction()
    {
        var view = UpgradeDialogStateModel.Evaluate(new UpgradeDialogInput(
            Reason: UpgradeReason.Automations,
            SellsAddOns: true,
            Tier: Tier.Pro,
            ShortcutCount: 5,
            CanStartTrial: false,
            OwnedPlus: false,
            OwnedProUpgrade: false,
            Offers: new[] { StoreOffer.Pro },
            TrialJustStarted: true));

        Assert.Equal(UpgradeDialogState.TrialStarted, view.State);
        Assert.Equal(Strings.Get("Trial_Started"), view.StatusLine);
        Assert.Equal(Strings.Get("Trial_Started"), view.FeedbackLine);
        Assert.True(view.ShowFeedbackLine);
        Assert.Equal(Strings.Get("Plan_Close"), view.SecondaryButtonText);
        Assert.False(view.ShowTrialAction);
        Assert.False(view.CanStartTrialAction);
        Assert.Equal(UpgradeDialogPrimaryAction.Close, view.PrimaryAction);
        Assert.Null(view.PrimaryOffer);
    }

    [Fact]
    public void Purchased_SwitchesSecondaryButtonToCloseAndShowsThanksLine()
    {
        var view = UpgradeDialogStateModel.Evaluate(new UpgradeDialogInput(
            Reason: UpgradeReason.Shortcuts,
            SellsAddOns: true,
            Tier: Tier.Pro,
            ShortcutCount: 10,
            CanStartTrial: false,
            OwnedPlus: false,
            OwnedProUpgrade: false,
            Offers: Array.Empty<StoreOffer>(),
            PurchaseCompleted: true));

        Assert.Equal(UpgradeDialogState.Purchased, view.State);
        Assert.Equal(Strings.Format("Plan_Thanks", PlanText.TierName(Tier.Pro)), view.StatusLine);
        Assert.Equal(view.StatusLine, view.FeedbackLine);
        Assert.True(view.ShowFeedbackLine);
        Assert.Equal(Strings.Get("Plan_Close"), view.SecondaryButtonText);
        Assert.False(view.ShowTrialAction);
        Assert.False(view.ShowOffersSection);
        Assert.False(view.AreOffersEnabled);
        Assert.Equal(UpgradeDialogPrimaryAction.Close, view.PrimaryAction);
        Assert.Null(view.PrimaryOffer);
    }

    [Fact]
    public void AllStates_HaveDistinctNonEmptyStatusLines()
    {
        var states = new[]
        {
            UpgradeDialogStateModel.Evaluate(new UpgradeDialogInput(UpgradeReason.Shortcuts, false, Tier.Free, 10, false, false, false, Array.Empty<StoreOffer>())),
            UpgradeDialogStateModel.Evaluate(new UpgradeDialogInput(UpgradeReason.Shortcuts, true, Tier.Free, 10, true, false, false, new[] { StoreOffer.Pro }, IsBuying: true)),
            UpgradeDialogStateModel.Evaluate(new UpgradeDialogInput(UpgradeReason.Shortcuts, true, Tier.Free, 10, false, false, false, new[] { StoreOffer.Pro }, CatalogUnavailable: true)),
            UpgradeDialogStateModel.Evaluate(new UpgradeDialogInput(UpgradeReason.Shortcuts, true, Tier.Pro, 10, false, false, false, new[] { StoreOffer.Pro }, TrialJustStarted: true)),
            UpgradeDialogStateModel.Evaluate(new UpgradeDialogInput(UpgradeReason.Shortcuts, true, Tier.Pro, 10, false, false, false, Array.Empty<StoreOffer>(), PurchaseCompleted: true)),
            UpgradeDialogStateModel.Evaluate(new UpgradeDialogInput(UpgradeReason.Shortcuts, true, Tier.Free, 10, true, false, false, new[] { StoreOffer.Pro })),
            UpgradeDialogStateModel.Evaluate(new UpgradeDialogInput(UpgradeReason.Shortcuts, true, Tier.Free, 10, false, false, false, new[] { StoreOffer.Pro })),
        };

        Assert.Equal(Enum.GetValues<UpgradeDialogState>().Length, states.Select(s => s.State).Distinct().Count());
        Assert.All(states, s => Assert.False(string.IsNullOrWhiteSpace(s.StatusLine)));
        Assert.Equal(states.Length, states.Select(s => s.StatusLine).Distinct().Count());
    }
}
