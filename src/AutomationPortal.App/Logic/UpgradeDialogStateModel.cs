using AutomationPortal.App.Dialogs;

namespace AutomationPortal.App.Logic;

/// <summary>Explicit UI state of the Upgrade dialog.</summary>
public enum UpgradeDialogState
{
    Unavailable,
    Buying,
    CatalogUnavailable,
    TrialStarted,
    Purchased,
    OffersWithTrial,
    OffersOnly,
}

/// <summary>The single primary action available in the current Upgrade dialog state.</summary>
public enum UpgradeDialogPrimaryAction
{
    None,
    StartTrial,
    BuyOffer,
    Close,
}

/// <summary>Input snapshot used to evaluate the Upgrade dialog state.</summary>
public sealed record UpgradeDialogInput(
    UpgradeReason Reason,
    bool SellsAddOns,
    Tier Tier,
    int ShortcutCount,
    bool CanStartTrial,
    bool OwnedPlus,
    bool OwnedProUpgrade,
    IReadOnlyList<StoreOffer> Offers,
    Func<StoreOffer, string?>? PriceOf = null,
    bool IsBuying = false,
    bool CatalogUnavailable = false,
    bool TrialJustStarted = false,
    bool PurchaseCompleted = false,
    string? FeedbackMessage = null);

/// <summary>UI state for a single Store offer row in the Upgrade dialog.</summary>
public sealed record UpgradeDialogOfferState(
    StoreOffer Offer,
    string Blurb,
    string BuyLabel,
    bool IsPrimaryAppearance,
    bool IsEnabled);

/// <summary>Explicit, unit-tested UI state for the Upgrade dialog.</summary>
public sealed record UpgradeDialogViewState(
    UpgradeDialogState State,
    bool CanShow,
    string Title,
    string BodyMessage,
    string StatusLine,
    string SecondaryButtonText,
    bool ShowTrialAction,
    bool CanStartTrialAction,
    IReadOnlyList<UpgradeDialogOfferState> OfferItems,
    bool ShowOffersSection,
    bool AreOffersEnabled,
    bool ShowCatalogBanner,
    string? CatalogBannerMessage,
    string? FeedbackLine,
    bool ShowFeedbackLine,
    UpgradeDialogPrimaryAction PrimaryAction,
    StoreOffer? PrimaryOffer);

/// <summary>Computes the honest status line, primary action, and valid controls for every Upgrade dialog state.</summary>
public static class UpgradeDialogStateModel
{
    public static UpgradeDialogViewState Evaluate(UpgradeDialogInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        var title = input.Reason == UpgradeReason.Automations
            ? Strings.Get("Plan_AutomationsTitle")
            : Strings.Get("Plan_ShortcutsTitle");

        var bodyMessage = input.Reason == UpgradeReason.Automations
            ? Strings.Get("Plan_AutomationsBody")
            : input.Tier == Tier.Plus
                ? Strings.Format("Plan_ShortcutsPlus", TierRules.PlusShortcuts, input.ShortcutCount)
                : Strings.Format("Plan_ShortcutsFree", TierRules.FreeShortcuts, input.ShortcutCount, TierRules.PlusShortcuts);

        var visibleOffers = input.SellsAddOns
            ? (input.Reason == UpgradeReason.Automations
                ? input.Offers.Where(o => o != StoreOffer.Plus || (!input.OwnedPlus && input.OwnedProUpgrade)).ToList()
                : input.Offers.ToList())
            : new List<StoreOffer>();

        var areOffersEnabled = !input.IsBuying;
        var priceOf = input.PriceOf ?? (_ => null);
        var offerItems = visibleOffers.Select(offer => new UpgradeDialogOfferState(
            Offer: offer,
            Blurb: PlanText.Blurb(offer),
            BuyLabel: PlanText.BuyLabel(offer, priceOf(offer)),
            IsPrimaryAppearance: !(offer == StoreOffer.Plus && visibleOffers.Count > 1),
            IsEnabled: areOffersEnabled)).ToList();

        var primaryOffer = offerItems.FirstOrDefault(o => o.IsPrimaryAppearance)?.Offer
            ?? (offerItems.Count > 0 ? offerItems[0].Offer : (StoreOffer?)null);

        if (input.IsBuying)
        {
            var openingStore = Strings.Get("Plan_OpeningStore");
            return new UpgradeDialogViewState(
                State: UpgradeDialogState.Buying,
                CanShow: true,
                Title: title,
                BodyMessage: bodyMessage,
                StatusLine: openingStore,
                SecondaryButtonText: Strings.Get("Plan_NotNow"),
                ShowTrialAction: input.CanStartTrial,
                CanStartTrialAction: false,
                OfferItems: offerItems,
                ShowOffersSection: offerItems.Count > 0,
                AreOffersEnabled: false,
                ShowCatalogBanner: false,
                CatalogBannerMessage: null,
                FeedbackLine: openingStore,
                ShowFeedbackLine: true,
                PrimaryAction: UpgradeDialogPrimaryAction.None,
                PrimaryOffer: null);
        }

        if (input.PurchaseCompleted)
        {
            var feedback = !string.IsNullOrWhiteSpace(input.FeedbackMessage)
                ? input.FeedbackMessage
                : Strings.Format("Plan_Thanks", PlanText.TierName(input.Tier));
            return new UpgradeDialogViewState(
                State: UpgradeDialogState.Purchased,
                CanShow: true,
                Title: title,
                BodyMessage: bodyMessage,
                StatusLine: feedback,
                SecondaryButtonText: Strings.Get("Plan_Close"),
                ShowTrialAction: false,
                CanStartTrialAction: false,
                OfferItems: offerItems,
                ShowOffersSection: offerItems.Count > 0,
                AreOffersEnabled: offerItems.Count > 0,
                ShowCatalogBanner: false,
                CatalogBannerMessage: null,
                FeedbackLine: feedback,
                ShowFeedbackLine: true,
                PrimaryAction: UpgradeDialogPrimaryAction.Close,
                PrimaryOffer: null);
        }

        if (input.TrialJustStarted)
        {
            var feedback = !string.IsNullOrWhiteSpace(input.FeedbackMessage)
                ? input.FeedbackMessage
                : Strings.Get("Trial_Started");
            return new UpgradeDialogViewState(
                State: UpgradeDialogState.TrialStarted,
                CanShow: true,
                Title: title,
                BodyMessage: bodyMessage,
                StatusLine: feedback,
                SecondaryButtonText: Strings.Get("Plan_Close"),
                ShowTrialAction: false,
                CanStartTrialAction: false,
                OfferItems: offerItems,
                ShowOffersSection: offerItems.Count > 0,
                AreOffersEnabled: offerItems.Count > 0,
                ShowCatalogBanner: false,
                CatalogBannerMessage: null,
                FeedbackLine: feedback,
                ShowFeedbackLine: true,
                PrimaryAction: UpgradeDialogPrimaryAction.Close,
                PrimaryOffer: null);
        }

        if (input.CatalogUnavailable)
        {
            var catalogMessage = Strings.Get("Plan_CatalogUnavailable");
            var primaryAction = input.CanStartTrial
                ? UpgradeDialogPrimaryAction.StartTrial
                : primaryOffer is not null
                    ? UpgradeDialogPrimaryAction.BuyOffer
                    : UpgradeDialogPrimaryAction.None;
            return new UpgradeDialogViewState(
                State: UpgradeDialogState.CatalogUnavailable,
                CanShow: input.SellsAddOns && (input.CanStartTrial || offerItems.Count > 0),
                Title: title,
                BodyMessage: bodyMessage,
                StatusLine: catalogMessage,
                SecondaryButtonText: Strings.Get("Plan_NotNow"),
                ShowTrialAction: input.CanStartTrial,
                CanStartTrialAction: input.CanStartTrial,
                OfferItems: offerItems,
                ShowOffersSection: offerItems.Count > 0,
                AreOffersEnabled: true,
                ShowCatalogBanner: true,
                CatalogBannerMessage: catalogMessage,
                FeedbackLine: null,
                ShowFeedbackLine: false,
                PrimaryAction: primaryAction,
                PrimaryOffer: primaryAction == UpgradeDialogPrimaryAction.BuyOffer ? primaryOffer : null);
        }

        if (!input.SellsAddOns || (!input.CanStartTrial && offerItems.Count == 0))
        {
            return new UpgradeDialogViewState(
                State: UpgradeDialogState.Unavailable,
                CanShow: false,
                Title: title,
                BodyMessage: bodyMessage,
                StatusLine: PlanText.YouHave(input.Tier),
                SecondaryButtonText: Strings.Get("Plan_Close"),
                ShowTrialAction: false,
                CanStartTrialAction: false,
                OfferItems: Array.Empty<UpgradeDialogOfferState>(),
                ShowOffersSection: false,
                AreOffersEnabled: false,
                ShowCatalogBanner: false,
                CatalogBannerMessage: null,
                FeedbackLine: null,
                ShowFeedbackLine: false,
                PrimaryAction: UpgradeDialogPrimaryAction.None,
                PrimaryOffer: null);
        }

        var feedbackLine = string.IsNullOrWhiteSpace(input.FeedbackMessage) ? null : input.FeedbackMessage;
        var showFeedback = feedbackLine is not null;

        if (input.CanStartTrial)
        {
            return new UpgradeDialogViewState(
                State: UpgradeDialogState.OffersWithTrial,
                CanShow: true,
                Title: title,
                BodyMessage: bodyMessage,
                StatusLine: Strings.Get("Trial_StartNote"),
                SecondaryButtonText: Strings.Get("Plan_NotNow"),
                ShowTrialAction: true,
                CanStartTrialAction: true,
                OfferItems: offerItems,
                ShowOffersSection: offerItems.Count > 0,
                AreOffersEnabled: true,
                ShowCatalogBanner: false,
                CatalogBannerMessage: null,
                FeedbackLine: feedbackLine,
                ShowFeedbackLine: showFeedback,
                PrimaryAction: UpgradeDialogPrimaryAction.StartTrial,
                PrimaryOffer: null);
        }

        return new UpgradeDialogViewState(
            State: UpgradeDialogState.OffersOnly,
            CanShow: true,
            Title: title,
            BodyMessage: bodyMessage,
            StatusLine: bodyMessage,
            SecondaryButtonText: Strings.Get("Plan_NotNow"),
            ShowTrialAction: false,
            CanStartTrialAction: false,
            OfferItems: offerItems,
            ShowOffersSection: true,
            AreOffersEnabled: true,
            ShowCatalogBanner: false,
            CatalogBannerMessage: null,
            FeedbackLine: feedbackLine,
            ShowFeedbackLine: showFeedback,
            PrimaryAction: UpgradeDialogPrimaryAction.BuyOffer,
            PrimaryOffer: primaryOffer);
    }
}
