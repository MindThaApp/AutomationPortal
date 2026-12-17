namespace AutomationPortal.App.Logic;

/// <summary>Lifecycle phase of the Settings › General plan card.</summary>
public enum PlanSettingsPhase
{
    Hidden,
    Idle,
    OpeningStore,
    CheckingPurchases,
    CatalogUnavailable,
    StatusMessage,
}

/// <summary>Inputs needed to compute the plan card state.</summary>
public sealed record PlanSettingsInput(
    bool SellsAddOns,
    Tier Tier,
    int? TrialDaysLeft,
    int? ShortcutCap,
    int ShortcutCount,
    bool CanStartTrial,
    IReadOnlyList<StoreOffer> Offers,
    PlanSettingsPhase ActivityPhase = PlanSettingsPhase.Idle,
    string? Message = null);

/// <summary>One offer button's presentation state.</summary>
public sealed record PlanOfferButtonState(
    StoreOffer Offer,
    bool IsPrimary,
    bool IsEnabled,
    string? DisabledReasonKey);

/// <summary>
/// Explicit, unit-tested state model for <see cref="Pages.PlanSettingsPanel"/>.
/// Guarantees one primary action per card, honest status lines per cause, and
/// disabled-reason tooltips whenever controls are busy.
/// </summary>
public sealed record PlanSettingsState(
    PlanSettingsPhase Phase,
    bool IsVisible,
    bool IsBusy,
    bool ShowOverCap,
    bool ShowStartTrial,
    bool StartTrialIsPrimary,
    bool StartTrialEnabled,
    IReadOnlyList<PlanOfferButtonState> OfferButtons,
    bool RestoreEnabled,
    bool ShowCatalogBanner,
    string? StatusMessage,
    string? BusyReasonKey)
{
    public static PlanSettingsState Evaluate(PlanSettingsInput input)
    {
        if (!input.SellsAddOns)
        {
            return new PlanSettingsState(
                Phase: PlanSettingsPhase.Hidden,
                IsVisible: false,
                IsBusy: false,
                ShowOverCap: false,
                ShowStartTrial: false,
                StartTrialIsPrimary: false,
                StartTrialEnabled: false,
                OfferButtons: Array.Empty<PlanOfferButtonState>(),
                RestoreEnabled: false,
                ShowCatalogBanner: false,
                StatusMessage: null,
                BusyReasonKey: null);
        }

        var phase = input.ActivityPhase switch
        {
            PlanSettingsPhase.OpeningStore => PlanSettingsPhase.OpeningStore,
            PlanSettingsPhase.CheckingPurchases => PlanSettingsPhase.CheckingPurchases,
            PlanSettingsPhase.CatalogUnavailable => PlanSettingsPhase.CatalogUnavailable,
            PlanSettingsPhase.StatusMessage when !string.IsNullOrWhiteSpace(input.Message) => PlanSettingsPhase.StatusMessage,
            _ => PlanSettingsPhase.Idle,
        };

        var isBusy = phase is PlanSettingsPhase.OpeningStore or PlanSettingsPhase.CheckingPurchases;
        string? busyReasonKey = phase switch
        {
            PlanSettingsPhase.OpeningStore => "Plan_OpeningStore",
            PlanSettingsPhase.CheckingPurchases => "Plan_Checking",
            _ => null,
        };

        var showOverCap = input.ShortcutCap is { } cap && input.ShortcutCount > cap;
        var showStartTrial = input.CanStartTrial;

        // Principle 2: at most one primary button on the card.
        // If the 14-day Pro trial is available, it is the single primary action.
        // Otherwise, the highest offer (Pro, or the sole offer) is primary.
        var offers = input.Offers ?? Array.Empty<StoreOffer>();
        var offerButtons = new List<PlanOfferButtonState>(offers.Count);
        for (var i = 0; i < offers.Count; i++)
        {
            var offer = offers[i];
            var isPrimary = !showStartTrial && (offers.Count == 1 || offer != StoreOffer.Plus);
            offerButtons.Add(new PlanOfferButtonState(offer, isPrimary, !isBusy, busyReasonKey));
        }

        var showCatalogBanner = phase == PlanSettingsPhase.CatalogUnavailable;
        var statusMessage = phase switch
        {
            PlanSettingsPhase.OpeningStore => null,
            PlanSettingsPhase.CheckingPurchases => null,
            PlanSettingsPhase.CatalogUnavailable => null,
            PlanSettingsPhase.StatusMessage => input.Message,
            _ => null,
        };

        return new PlanSettingsState(
            Phase: phase,
            IsVisible: true,
            IsBusy: isBusy,
            ShowOverCap: showOverCap,
            ShowStartTrial: showStartTrial,
            StartTrialIsPrimary: showStartTrial,
            StartTrialEnabled: !isBusy,
            OfferButtons: offerButtons,
            RestoreEnabled: !isBusy,
            ShowCatalogBanner: showCatalogBanner,
            StatusMessage: statusMessage,
            BusyReasonKey: busyReasonKey);
    }
}
