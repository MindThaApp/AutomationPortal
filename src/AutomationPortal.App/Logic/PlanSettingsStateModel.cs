using AutomationPortal.App.Dialogs;

namespace AutomationPortal.App.Logic;

/// <summary>Explicit UI state of the Settings › General plan card.</summary>
public enum PlanSettingsState
{
    Hidden,
    Buying,
    Restoring,
    CatalogUnavailable,
    ProOwned,
    ProTrialActive,
    PlusOwned,
    FreeWithTrialAvailable,
    Free,
}

/// <summary>Active background operation in the plan card.</summary>
public enum PlanSettingsBusyKind
{
    None,
    Buying,
    Restoring,
}

/// <summary>The single primary action available in the current plan card state.</summary>
public enum PlanSettingsPrimaryAction
{
    None,
    StartTrial,
    BuyOffer,
    RestorePurchases,
}

/// <summary>Input snapshot used to evaluate the plan card state.</summary>
public sealed record PlanSettingsInput(
    bool SellsAddOns,
    Tier Tier,
    int? TrialDaysLeft,
    int? ShortcutCap,
    int ShortcutCount,
    bool CanStartTrial,
    IReadOnlyList<StoreOffer> Offers,
    Func<StoreOffer, string?>? PriceOf = null,
    PlanSettingsBusyKind Busy = PlanSettingsBusyKind.None,
    bool CatalogUnavailable = false,
    string? FeedbackMessage = null);

/// <summary>UI state for a single Store offer row in the plan card.</summary>
public sealed record PlanSettingsOfferState(
    StoreOffer Offer,
    string Blurb,
    string BuyLabel,
    bool IsPrimaryAppearance,
    bool IsEnabled);

/// <summary>Explicit, unit-tested UI state for the Settings › General plan card.</summary>
public sealed record PlanSettingsViewState(
    PlanSettingsState State,
    bool IsVisible,
    string StatusLine,
    string YouHaveLine,
    string? OverCapLine,
    bool ShowOverCap,
    bool ShowTrialAction,
    bool CanStartTrialAction,
    IReadOnlyList<PlanSettingsOfferState> OfferItems,
    bool ShowOffersSection,
    bool CanRestore,
    bool ShowCatalogBanner,
    string? CatalogBannerMessage,
    string? FeedbackLine,
    bool ShowFeedbackLine,
    PlanSettingsPrimaryAction PrimaryAction,
    StoreOffer? PrimaryOffer);

/// <summary>Computes the honest status line, primary action, and valid controls for every plan card state.</summary>
public static class PlanSettingsStateModel
{
    public static PlanSettingsViewState Evaluate(PlanSettingsInput input)
    {
        if (!input.SellsAddOns)
        {
            return new PlanSettingsViewState(
                State: PlanSettingsState.Hidden,
                IsVisible: false,
                StatusLine: "",
                YouHaveLine: "",
                OverCapLine: null,
                ShowOverCap: false,
                ShowTrialAction: false,
                CanStartTrialAction: false,
                OfferItems: Array.Empty<PlanSettingsOfferState>(),
                ShowOffersSection: false,
                CanRestore: false,
                ShowCatalogBanner: false,
                CatalogBannerMessage: null,
                FeedbackLine: null,
                ShowFeedbackLine: false,
                PrimaryAction: PlanSettingsPrimaryAction.None,
                PrimaryOffer: null);
        }

        var isBusy = input.Busy != PlanSettingsBusyKind.None;
        var youHave = PlanText.YouHave(input.Tier);
        if (input.TrialDaysLeft is { } left)
            youHave += " " + PlanText.TrialLine(left);

        var overCap = input.ShortcutCap is { } cap && input.ShortcutCount > cap;
        var overCapLine = overCap ? Strings.Format("Plan_OverCap", input.ShortcutCount) : null;

        var offers = input.Offers ?? Array.Empty<StoreOffer>();
        var offerItems = new List<PlanSettingsOfferState>(offers.Count);
        StoreOffer? primaryOffer = null;
        foreach (var offer in offers)
        {
            var isPrimary = !(offer == StoreOffer.Plus && offers.Count > 1);
            if (isPrimary && primaryOffer is null)
                primaryOffer = offer;

            var price = input.PriceOf?.Invoke(offer);
            offerItems.Add(new PlanSettingsOfferState(
                Offer: offer,
                Blurb: PlanText.Blurb(offer),
                BuyLabel: PlanText.BuyLabel(offer, price),
                IsPrimaryAppearance: isPrimary,
                IsEnabled: !isBusy));
        }

        var showCatalogBanner = input.CatalogUnavailable && !isBusy;
        var catalogMessage = showCatalogBanner ? Strings.Get("Plan_CatalogUnavailable") : null;

        string? feedbackLine = input.Busy switch
        {
            PlanSettingsBusyKind.Buying => Strings.Get("Plan_OpeningStore"),
            PlanSettingsBusyKind.Restoring => Strings.Get("Plan_Checking"),
            _ when showCatalogBanner => null,
            _ => string.IsNullOrEmpty(input.FeedbackMessage) ? null : input.FeedbackMessage,
        };

        var state = input.Busy switch
        {
            PlanSettingsBusyKind.Buying => PlanSettingsState.Buying,
            PlanSettingsBusyKind.Restoring => PlanSettingsState.Restoring,
            _ when showCatalogBanner => PlanSettingsState.CatalogUnavailable,
            _ when input.TrialDaysLeft is not null => PlanSettingsState.ProTrialActive,
            _ when input.Tier == Tier.Pro => PlanSettingsState.ProOwned,
            _ when input.Tier == Tier.Plus => PlanSettingsState.PlusOwned,
            _ when input.CanStartTrial => PlanSettingsState.FreeWithTrialAvailable,
            _ => PlanSettingsState.Free,
        };

        var statusLine = state switch
        {
            PlanSettingsState.Buying => Strings.Get("Plan_OpeningStore"),
            PlanSettingsState.Restoring => Strings.Get("Plan_Checking"),
            PlanSettingsState.CatalogUnavailable => Strings.Get("Plan_CatalogUnavailable"),
            _ => youHave,
        };

        PlanSettingsPrimaryAction primaryAction;
        StoreOffer? selectedPrimaryOffer = null;
        if (isBusy)
        {
            primaryAction = PlanSettingsPrimaryAction.None;
        }
        else if (input.CanStartTrial)
        {
            primaryAction = PlanSettingsPrimaryAction.StartTrial;
        }
        else if (offerItems.Count > 0)
        {
            primaryAction = PlanSettingsPrimaryAction.BuyOffer;
            selectedPrimaryOffer = primaryOffer ?? offerItems[0].Offer;
        }
        else
        {
            primaryAction = PlanSettingsPrimaryAction.RestorePurchases;
        }

        return new PlanSettingsViewState(
            State: state,
            IsVisible: true,
            StatusLine: statusLine,
            YouHaveLine: youHave,
            OverCapLine: overCapLine,
            ShowOverCap: overCap,
            ShowTrialAction: input.CanStartTrial,
            CanStartTrialAction: input.CanStartTrial && !isBusy,
            OfferItems: offerItems,
            ShowOffersSection: input.CanStartTrial || offerItems.Count > 0,
            CanRestore: !isBusy,
            ShowCatalogBanner: showCatalogBanner,
            CatalogBannerMessage: catalogMessage,
            FeedbackLine: feedbackLine,
            ShowFeedbackLine: !string.IsNullOrEmpty(feedbackLine),
            PrimaryAction: primaryAction,
            PrimaryOffer: selectedPrimaryOffer);
    }
}
