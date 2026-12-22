using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using AutomationPortal.App.Infrastructure;
using AutomationPortal.App.Logic;
using AutomationPortal.App.Services;
using Wpf.Ui.Controls;

namespace AutomationPortal.App.Dialogs;

public enum UpgradeReason { Shortcuts, Automations }

/// <summary>
/// Shown when a new shortcut or automation needs a bigger plan. Says what's safe (everything the person has keeps working),
/// offers what the plan rules allow with Store prices, and buys through the Store. Never changes a shortcut or an automation.
/// </summary>
public static class UpgradeDialog
{
    private static FlowDialog? _open;

    public static async Task ShowAsync(AppHost host, Window? owner, UpgradeReason reason)
    {
        var plan = host.Plan;
        var initialState = EvaluateState(host, reason);
        if (!initialState.CanShow) return;
        if (_open is { IsVisible: true } already) { AutomationPortal.Core.WindowActivation.Run(() => already.Activate()); return; }

        var isBuying = false;
        var catalogUnavailable = false;
        var trialJustStarted = false;
        var purchaseCompleted = false;
        var feedbackIsError = false;
        string? feedbackMessage = null;

        var body = BuildContent(
            initialState.BodyMessage,
            out var bodyText,
            out var offers,
            out var catalogBanner,
            out var catalogBannerText,
            out var status,
            out var statusCopyDetails,
            onDismissCatalog: () => { catalogUnavailable = false; });

        var dlg = new FlowDialog(initialState.Title, body, primaryText: null, secondaryText: initialState.SecondaryButtonText, width: 500);
        _open = dlg;

        void Apply()
        {
            var viewState = EvaluateState(
                host,
                reason,
                isBuying: isBuying,
                catalogUnavailable: catalogUnavailable,
                trialJustStarted: trialJustStarted,
                purchaseCompleted: purchaseCompleted,
                feedbackMessage: feedbackMessage);

            bodyText.Text = viewState.BodyMessage;
            dlg.SetSecondaryText(viewState.SecondaryButtonText);

            catalogBannerText.Text = viewState.CatalogBannerMessage ?? "";
            catalogBanner.Visibility = viewState.ShowCatalogBanner ? Visibility.Visible : Visibility.Collapsed;

            status.Text = viewState.FeedbackLine ?? "";
            status.SetResourceReference(Control.ForegroundProperty, feedbackIsError ? "DsCriticalBrush" : "DsTextSecondaryBrush");
            status.Visibility = viewState.ShowFeedbackLine ? Visibility.Visible : Visibility.Collapsed;
            statusCopyDetails.Visibility = viewState.ShowFeedbackLine && feedbackIsError ? Visibility.Visible : Visibility.Collapsed;

            offers.Children.Clear();
            var actionButtons = new List<System.Windows.Controls.Primitives.ButtonBase>();
            if (viewState.ShowTrialAction)
            {
                var trialRow = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
                var start = new Wpf.Ui.Controls.Button
                {
                    Content = Strings.Get("Trial_StartButton"),
                    Appearance = ControlAppearance.Primary,
                    Margin = new Thickness(0, 0, 0, 4),
                    MinWidth = 160,
                    IsEnabled = viewState.CanStartTrialAction,
                };
                AutomationProperties.SetName(start, Strings.Get("Trial_StartButton").Replace("_", ""));
                start.Click += (_, _) =>
                {
                    catalogUnavailable = false;
                    var started = plan.StartTrial();
                    trialJustStarted = started;
                    feedbackIsError = !started;
                    feedbackMessage = Strings.Get(started ? "Trial_Started" : "Trial_StartFailed");
                    Apply();
                };
                trialRow.Children.Add(start);
                actionButtons.Add(start);
                trialRow.Children.Add(Ui.Selectable(Strings.Get("Trial_StartNote"), secondary: true, size: 13));
                offers.Children.Add(trialRow);
            }

            if (viewState.ShowOffersSection)
            {
                foreach (var offerItem in viewState.OfferItems)
                {
                    var row = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
                    row.Children.Add(Ui.Selectable(offerItem.Blurb, secondary: true, size: 13));
                    var button = new Wpf.Ui.Controls.Button
                    {
                        Content = offerItem.BuyLabel,
                        Appearance = offerItem.IsPrimaryAppearance ? ControlAppearance.Primary : ControlAppearance.Secondary,
                        Margin = new Thickness(0, 4, 0, 0),
                        MinWidth = 160,
                        IsEnabled = offerItem.IsEnabled,
                    };
                    AutomationProperties.SetName(button, offerItem.BuyLabel);
                    var selectedOffer = offerItem.Offer;
                    button.Click += async (_, _) =>
                    {
                        isBuying = true;
                        catalogUnavailable = false;
                        feedbackIsError = false;
                        feedbackMessage = null;
                        Apply();
                        var reply = await plan.BuyAsync(selectedOffer, new WindowInteropHelper(dlg).Handle);
                        isBuying = false;
                        if (reply.Status == PurchaseStatus.CatalogUnavailable)
                        {
                            catalogUnavailable = true;
                            feedbackIsError = false;
                            feedbackMessage = null;
                        }
                        else
                        {
                            catalogUnavailable = false;
                            feedbackIsError = reply.Status is not (PurchaseStatus.Succeeded or PurchaseStatus.AlreadyPurchased or PurchaseStatus.NotPurchased);
                            feedbackMessage = PlanText.PurchaseLine(reply);
                        }
                        if (reply.Status is PurchaseStatus.Succeeded or PurchaseStatus.AlreadyPurchased)
                            purchaseCompleted = true;
                        Apply();
                    };
                    row.Children.Add(button);
                    actionButtons.Add(button);
                    offers.Children.Add(row);
                }
            }

            SetEnabled(offers, viewState.AreOffersEnabled);
            AutomationPortal.Editor.UI.AccessKeys.Apply(actionButtons);
        }

        // Wire dismiss so it also re-evaluates the view state.
        if (catalogBanner.Child is Grid g && g.Children.OfType<Wpf.Ui.Controls.Button>().FirstOrDefault(b => Grid.GetColumn(b) == 2) is { } dismiss)
            dismiss.Click += (_, _) => Apply();

        Apply();
        EventHandler onChanged = (_, _) => dlg.Dispatcher.BeginInvoke(() => { if (dlg.IsVisible && !isBuying) Apply(); });
        plan.Changed += onChanged;
        dlg.Closed += (_, _) => { plan.Changed -= onChanged; if (ReferenceEquals(_open, dlg)) _open = null; };
        _ = plan.LoadPricesAsync();
        await dlg.ShowTopmostAsync(default, owner);
    }

    private static UpgradeDialogViewState EvaluateState(
        AppHost host,
        UpgradeReason reason,
        bool isBuying = false,
        bool catalogUnavailable = false,
        bool trialJustStarted = false,
        bool purchaseCompleted = false,
        string? feedbackMessage = null)
    {
        var plan = host.Plan;
        return UpgradeDialogStateModel.Evaluate(new UpgradeDialogInput(
            Reason: reason,
            SellsAddOns: plan.SellsAddOns,
            Tier: plan.Tier,
            ShortcutCount: host.Library.All.Count,
            CanStartTrial: plan.CanStartTrial,
            OwnedPlus: plan.Owned.Plus,
            OwnedProUpgrade: plan.Owned.ProUpgrade,
            Offers: plan.Offers,
            PriceOf: plan.PriceOf,
            IsBuying: isBuying,
            CatalogUnavailable: catalogUnavailable,
            TrialJustStarted: trialJustStarted,
            PurchaseCompleted: purchaseCompleted,
            FeedbackMessage: feedbackMessage));
    }

    internal static StackPanel BuildContent(
        string initialBodyMessage,
        out System.Windows.Controls.TextBox bodyText,
        out StackPanel offers,
        out Border catalogBanner,
        out System.Windows.Controls.TextBox catalogBannerText,
        out System.Windows.Controls.TextBox status,
        out Wpf.Ui.Controls.Button statusCopyDetails,
        Action? onDismissCatalog = null)
    {
        var body = new StackPanel();
        bodyText = Ui.Selectable(initialBodyMessage, size: 14);
        body.Children.Add(bodyText);

        offers = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
        body.Children.Add(offers);

        (catalogBanner, catalogBannerText, _) = Ui.ProblemBanner(
            onDismiss: onDismissCatalog ?? (() => { }),
            critical: true);
        catalogBanner.Margin = new Thickness(0, 10, 0, 0);
        body.Children.Add(catalogBanner);

        var statusBox = Ui.Selectable("", secondary: true, size: 13);
        statusBox.Margin = new Thickness(0, 10, 0, 0);
        statusBox.Visibility = Visibility.Collapsed;
        AutomationProperties.SetLiveSetting(statusBox, System.Windows.Automation.AutomationLiveSetting.Polite);
        status = statusBox;
        body.Children.Add(statusBox);

        statusCopyDetails = Ui.CopyDetailsButton(() => statusBox.Text);
        statusCopyDetails.HorizontalAlignment = HorizontalAlignment.Left;
        statusCopyDetails.Margin = new Thickness(0, 6, 0, 0);
        statusCopyDetails.Visibility = Visibility.Collapsed;
        body.Children.Add(statusCopyDetails);
        return body;
    }

    private static void SetEnabled(Panel panel, bool on) => panel.IsEnabled = on;
}

/// <summary>Words for plans and offers, shared by Settings and the upgrade window.</summary>
public static class PlanText
{
    public static string TierName(Tier tier) => tier switch
    {
        Tier.Pro => Strings.Get("Plan_TierPro"),
        Tier.Plus => Strings.Get("Plan_TierPlus"),
        _ => Strings.Get("Plan_TierFree"),
    };

    /// <summary>"Pro trial: 5 days left".</summary>
    public static string TrialLine(int daysLeft) => daysLeft == 1 ? Strings.Get("Trial_ChipOne") : Strings.Format("Trial_Chip", daysLeft);

    public static string YouHave(Tier tier) => tier switch
    {
        Tier.Pro => Strings.Get("Plan_YouHavePro"),
        Tier.Plus => Strings.Format("Plan_YouHavePlus", TierRules.PlusShortcuts),
        _ => Strings.Format("Plan_YouHaveFree", TierRules.FreeShortcuts),
    };

    public static string Blurb(StoreOffer offer) => offer switch
    {
        StoreOffer.Plus => Strings.Format("Plan_PlusBlurb", TierRules.PlusShortcuts),
        StoreOffer.Pro => Strings.Get("Plan_ProBlurb"),
        _ => Strings.Get("Plan_UpgradeBlurb"),
    };

    /// <summary>"Get Plus for $6.99"; without a known price just "Get Plus".</summary>
    public static string BuyLabel(StoreOffer offer, string? price)
    {
        var verb = offer switch
        {
            StoreOffer.Plus => Strings.Get("Plan_GetPlus"),
            StoreOffer.Pro => Strings.Get("Plan_GetPro"),
            _ => Strings.Get("Plan_UpgradeToPro"),
        };
        return string.IsNullOrWhiteSpace(price) ? verb : Strings.Format("Plan_WithPrice", verb, price);
    }

    /// <summary>One line after a purchase: thanks, nothing (the person closed the Store window), or one plain sentence.</summary>
    public static string? PurchaseLine(PurchaseReply reply) => reply.Status switch
    {
        PurchaseStatus.Succeeded or PurchaseStatus.AlreadyPurchased => Strings.Format("Plan_Thanks", TierName(reply.Tier)),
        PurchaseStatus.NotPurchased => null,
        PurchaseStatus.CatalogUnavailable => Strings.Get("Plan_CatalogUnavailable"),
        _ => Strings.Get("Plan_PurchaseProblem"),
    };

    public static string RestoreLine(RefreshOutcome outcome, Tier tier) => outcome switch
    {
        RefreshOutcome.StoreUnavailable => Strings.Get("Plan_RestoreProblem"),
        RefreshOutcome.Changed => Strings.Format("Plan_RestoreChanged", TierName(tier)),
        _ => Strings.Format("Plan_RestoreUpToDate", TierName(tier)),
    };
}
