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
        string? feedbackMessage = null;

        var body = new StackPanel();
        var bodyText = Ui.SelectableText(initialState.BodyMessage, size: 14, isTabStop: false);
        body.Children.Add(bodyText);

        var offers = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
        body.Children.Add(offers);
        var catalogBannerText = Ui.SelectableText("", size: 13, isTabStop: false);
        catalogBannerText.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetLiveSetting(catalogBannerText, System.Windows.Automation.AutomationLiveSetting.Polite);
        var catalogBanner = new Border
        {
            Padding = new Thickness(12, 8, 8, 8),
            CornerRadius = AutomationPortal.Editor.Radius.Card,
            BorderThickness = new Thickness(1),
            Visibility = Visibility.Collapsed,
            Margin = new Thickness(0, 10, 0, 0),
        };
        catalogBanner.SetResourceReference(Border.BackgroundProperty, "DsCardBrush");
        catalogBanner.SetResourceReference(Border.BorderBrushProperty, "DsStrokeBrush");
        var bannerGrid = new Grid();
        bannerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bannerGrid.ColumnDefinitions.Add(new ColumnDefinition());
        bannerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var bannerIcon = new SymbolIcon(SymbolRegular.Info24) { FontSize = 18, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        bannerIcon.SetResourceReference(Control.ForegroundProperty, "DsAccentTextBrush");
        bannerGrid.Children.Add(bannerIcon);
        Grid.SetColumn(catalogBannerText, 1);
        bannerGrid.Children.Add(catalogBannerText);
        var bannerClose = new Wpf.Ui.Controls.Button
        {
            Appearance = ControlAppearance.Transparent,
            Icon = new SymbolIcon(SymbolRegular.Dismiss16),
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = Strings.Get("AutomationsPage_Dismiss_Tip"),
        };
        AutomationProperties.SetName(bannerClose, Strings.Get("AutomationsPage_Dismiss_Name"));
        bannerClose.Click += (_, _) => catalogBanner.Visibility = Visibility.Collapsed;
        Grid.SetColumn(bannerClose, 2);
        bannerGrid.Children.Add(bannerClose);
        catalogBanner.Child = bannerGrid;
        body.Children.Add(catalogBanner);
        var status = Ui.SelectableText("", size: 13, brush: "DsTextSecondaryBrush", isTabStop: false);
        status.Margin = new Thickness(0, 10, 0, 0);
        status.Visibility = Visibility.Collapsed;
        AutomationProperties.SetLiveSetting(status, System.Windows.Automation.AutomationLiveSetting.Polite);
        body.Children.Add(status);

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
            status.Visibility = viewState.ShowFeedbackLine ? Visibility.Visible : Visibility.Collapsed;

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
                    feedbackMessage = Strings.Get(started ? "Trial_Started" : "Trial_StartFailed");
                    Apply();
                };
                trialRow.Children.Add(start);
                actionButtons.Add(start);
                trialRow.Children.Add(Ui.Text(Strings.Get("Trial_StartNote"), secondary: true, size: 13));
                offers.Children.Add(trialRow);
            }

            if (viewState.ShowOffersSection)
            {
                foreach (var offerItem in viewState.OfferItems)
                {
                    var row = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
                    row.Children.Add(Ui.Text(offerItem.Blurb, secondary: true, size: 13));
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
                        feedbackMessage = null;
                        Apply();
                        var reply = await plan.BuyAsync(selectedOffer, new WindowInteropHelper(dlg).Handle);
                        isBuying = false;
                        if (reply.Status == PurchaseStatus.CatalogUnavailable)
                        {
                            catalogUnavailable = true;
                            feedbackMessage = null;
                        }
                        else
                        {
                            catalogUnavailable = false;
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
