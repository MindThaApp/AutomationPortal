using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using AutomationPortal.App.Dialogs;
using AutomationPortal.App.Infrastructure;
using AutomationPortal.App.Logic;
using AutomationPortal.App.Services;
using Wpf.Ui.Controls;
using TextBox = System.Windows.Controls.TextBox;

namespace AutomationPortal.App.Pages;

/// <summary>
/// Settings › General: "Automation Portal Plus and Pro". The current plan, buy buttons with Store prices, and Restore purchases.
/// Not shown at all in builds without package identity (they are Pro and sell nothing).
/// </summary>
public sealed class PlanSettingsPanel : Border
{
    private readonly AppHost _host;
    private readonly TextBox _youHave;
    private readonly TextBox _overCap;
    private readonly WrapPanel _offers = new();
    private readonly Wpf.Ui.Controls.Button _restore;
    private readonly Border _catalogBanner;
    private readonly TextBox _catalogBannerText;
    private readonly TextBox _status;
    private readonly Wpf.Ui.Controls.Button _statusCopyDetails;
    private PlanSettingsPhase _activityPhase = PlanSettingsPhase.Idle;
    private string? _statusMessage;
    private bool _statusIsError;

    public PlanSettingsPanel(AppHost host)
    {
        _host = host;
        Padding = new Thickness(16, 12, 16, 12);
        Margin = new Thickness(0, 0, 0, 6);
        CornerRadius = AutomationPortal.Editor.Radius.Control;
        BorderThickness = new Thickness(1);
        SetResourceReference(BackgroundProperty, "DsCardBrush");
        SetResourceReference(BorderBrushProperty, "DsStrokeBrush");
        AutomationProperties.SetName(this, Strings.Get("Plan_CardTitle"));

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var icon = new SymbolIcon(SymbolRegular.Premium24) { FontSize = 20, Margin = new Thickness(0, 2, 14, 0), VerticalAlignment = VerticalAlignment.Top };
        grid.Children.Add(icon);

        var stack = new StackPanel();
        Grid.SetColumn(stack, 1);
        grid.Children.Add(stack);
        stack.Children.Add(Ui.Selectable(Strings.Get("Plan_CardTitle"), size: 14));
        _youHave = Ui.Selectable("", secondary: true, size: 13);
        stack.Children.Add(_youHave);
        _overCap = Ui.Selectable("", secondary: true, size: 13);
        stack.Children.Add(_overCap);
        _offers.Margin = new Thickness(0, 8, 0, 0);
        stack.Children.Add(_offers);

        _restore = new Wpf.Ui.Controls.Button
        {
            Content = Strings.Get("Plan_RestorePurchases"), Appearance = ControlAppearance.Transparent, Icon = new SymbolIcon(SymbolRegular.ArrowClockwise24),
            ToolTip = Strings.Get("Plan_RestoreTip"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-8, 4, 0, 0),
        };
        AutomationProperties.SetName(_restore, Strings.Get("Plan_RestorePurchases"));
        AutomationProperties.SetHelpText(_restore, Strings.Get("Plan_RestoreTip"));
        _restore.Click += async (_, _) => await RestoreAsync();
        stack.Children.Add(_restore);

        (_catalogBanner, _catalogBannerText, _) = Ui.ProblemBanner(
            onDismiss: () => { _activityPhase = PlanSettingsPhase.Idle; Show(); },
            critical: true);
        _catalogBanner.Margin = new Thickness(0, 6, 0, 0);
        stack.Children.Add(_catalogBanner);

        _status = Ui.Selectable("", secondary: true, size: 13);
        _status.Margin = new Thickness(0, 4, 0, 0);
        _status.Visibility = Visibility.Collapsed;
        AutomationProperties.SetLiveSetting(_status, System.Windows.Automation.AutomationLiveSetting.Polite);
        stack.Children.Add(_status);

        _statusCopyDetails = Ui.CopyDetailsButton(() => _status.Text);
        _statusCopyDetails.HorizontalAlignment = HorizontalAlignment.Left;
        _statusCopyDetails.Margin = new Thickness(0, 6, 0, 0);
        _statusCopyDetails.Visibility = Visibility.Collapsed;
        stack.Children.Add(_statusCopyDetails);

        Child = grid;

        EventHandler onPlan = (_, _) => Dispatcher.BeginInvoke(Show);
        EventHandler<AutomationPortal.Core.LibraryChangedEventArgs> onLibrary = (_, _) => Dispatcher.BeginInvoke(Show);
        Loaded += (_, _) =>
        {
            _host.Plan.Changed += onPlan;
            _host.Library.Changed += onLibrary;
            Show();
            _ = _host.Plan.LoadPricesAsync();
        };
        Unloaded += (_, _) => { _host.Plan.Changed -= onPlan; _host.Library.Changed -= onLibrary; };
        Show();
    }

    private void Show()
    {
        var plan = _host.Plan;
        var count = _host.Library.All.Count;
        var state = PlanSettingsState.Evaluate(new PlanSettingsInput(
            SellsAddOns: plan.SellsAddOns,
            Tier: plan.Tier,
            TrialDaysLeft: plan.TrialDaysLeft,
            ShortcutCap: plan.ShortcutCap,
            ShortcutCount: count,
            CanStartTrial: plan.CanStartTrial,
            Offers: plan.Offers,
            ActivityPhase: _activityPhase,
            Message: _statusMessage));

        ApplyState(state, count);
    }

    internal void ApplyStateForTest(PlanSettingsPhase phase, string? message = null, bool isError = false)
    {
        _activityPhase = phase;
        _statusMessage = message;
        _statusIsError = isError;
        var state = PlanSettingsState.Evaluate(new PlanSettingsInput(
            SellsAddOns: true,
            Tier: Tier.Free,
            TrialDaysLeft: null,
            ShortcutCap: TierRules.FreeShortcuts,
            ShortcutCount: _host.Library.All.Count,
            CanStartTrial: false,
            Offers: new[] { StoreOffer.Plus, StoreOffer.Pro },
            ActivityPhase: phase,
            Message: message));
        ApplyState(state, _host.Library.All.Count);
    }

    private void ApplyState(PlanSettingsState state, int count)
    {
        var plan = _host.Plan;
        Visibility = state.IsVisible ? Visibility.Visible : Visibility.Collapsed;
        if (!state.IsVisible) return;

        _youHave.Text = PlanText.YouHave(plan.Tier);
        if (plan.TrialDaysLeft is { } left) _youHave.Text += " " + PlanText.TrialLine(left);

        _overCap.Text = state.ShowOverCap ? Strings.Format("Plan_OverCap", count) : "";
        _overCap.Visibility = state.ShowOverCap ? Visibility.Visible : Visibility.Collapsed;

        var busyTip = state.BusyReasonKey is null ? null : Strings.Get(state.BusyReasonKey);

        _offers.Children.Clear();
        if (state.ShowStartTrial)
        {
            var trialTip = busyTip ?? Strings.Get("Trial_StartNote");
            var start = new Wpf.Ui.Controls.Button
            {
                Content = Strings.Get("Trial_StartButton"),
                Appearance = state.StartTrialIsPrimary ? ControlAppearance.Primary : ControlAppearance.Secondary,
                MinWidth = 160,
                Margin = new Thickness(0, 0, 8, 8),
                IsEnabled = state.StartTrialEnabled,
                ToolTip = trialTip,
            };
            ToolTipService.SetShowOnDisabled(start, true);
            AutomationProperties.SetName(start, Strings.Get("Trial_StartButton").Replace("_", ""));
            AutomationProperties.SetHelpText(start, trialTip);
            start.Click += (_, _) =>
            {
                var ok = _host.Plan.StartTrial();
                SetStatus(Strings.Get(ok ? "Trial_Started" : "Trial_StartFailed"), isError: !ok);
            };
            _offers.Children.Add(start);
        }

        foreach (var btn in state.OfferButtons)
        {
            var label = PlanText.BuyLabel(btn.Offer, plan.PriceOf(btn.Offer));
            var tip = busyTip ?? PlanText.Blurb(btn.Offer);
            var buy = new Wpf.Ui.Controls.Button
            {
                Content = label,
                Appearance = btn.IsPrimary ? ControlAppearance.Primary : ControlAppearance.Secondary,
                MinWidth = 160,
                Margin = new Thickness(0, 0, 8, 8),
                IsEnabled = btn.IsEnabled,
                ToolTip = tip,
            };
            ToolTipService.SetShowOnDisabled(buy, true);
            AutomationProperties.SetName(buy, label);
            AutomationProperties.SetHelpText(buy, tip);
            var offer = btn.Offer;
            buy.Click += async (_, _) => await BuyAsync(offer);
            _offers.Children.Add(buy);
        }

        _offers.Visibility = _offers.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        var restoreTip = busyTip ?? Strings.Get("Plan_RestoreTip");
        _restore.IsEnabled = state.RestoreEnabled;
        _restore.ToolTip = restoreTip;
        ToolTipService.SetShowOnDisabled(_restore, true);
        AutomationProperties.SetHelpText(_restore, restoreTip);

        if (state.ShowCatalogBanner)
        {
            _status.Text = "";
            _status.Visibility = Visibility.Collapsed;
            _statusCopyDetails.Visibility = Visibility.Collapsed;
            _catalogBannerText.Text = Strings.Get("Plan_CatalogUnavailable");
            _catalogBanner.Visibility = Visibility.Visible;
        }
        else
        {
            _catalogBanner.Visibility = Visibility.Collapsed;
            var statusLine = busyTip ?? state.StatusMessage ?? "";
            _status.Text = statusLine;
            _status.SetResourceReference(Control.ForegroundProperty, _statusIsError && busyTip is null ? "DsCriticalBrush" : "DsTextSecondaryBrush");
            _status.Visibility = string.IsNullOrEmpty(statusLine) ? Visibility.Collapsed : Visibility.Visible;
            _statusCopyDetails.Visibility = _statusIsError && busyTip is null && !string.IsNullOrEmpty(statusLine) ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void SetStatus(string? text, bool isError = false)
    {
        _statusMessage = text;
        _statusIsError = isError && !string.IsNullOrWhiteSpace(text);
        _activityPhase = string.IsNullOrWhiteSpace(text) ? PlanSettingsPhase.Idle : PlanSettingsPhase.StatusMessage;
        Show();
    }

    private async Task BuyAsync(StoreOffer offer)
    {
        if (_activityPhase is PlanSettingsPhase.OpeningStore or PlanSettingsPhase.CheckingPurchases) return;
        _activityPhase = PlanSettingsPhase.OpeningStore;
        _statusMessage = null;
        _statusIsError = false;
        Show();
        try
        {
            var owner = Window.GetWindow(this);
            var handle = owner is null ? IntPtr.Zero : new WindowInteropHelper(owner).Handle;
            var reply = await _host.Plan.BuyAsync(offer, handle);
            if (reply.Status == PurchaseStatus.CatalogUnavailable)
            {
                _activityPhase = PlanSettingsPhase.CatalogUnavailable;
                _statusMessage = null;
                _statusIsError = false;
                Show();
            }
            else
            {
                var isErr = reply.Status is not (PurchaseStatus.Succeeded or PurchaseStatus.AlreadyPurchased or PurchaseStatus.NotPurchased);
                SetStatus(PlanText.PurchaseLine(reply), isError: isErr);
            }
        }
        catch
        {
            _activityPhase = PlanSettingsPhase.Idle;
            _statusMessage = null;
            _statusIsError = false;
            Show();
            throw;
        }
    }

    private async Task RestoreAsync()
    {
        if (_activityPhase is PlanSettingsPhase.OpeningStore or PlanSettingsPhase.CheckingPurchases) return;
        _activityPhase = PlanSettingsPhase.CheckingPurchases;
        _statusMessage = null;
        _statusIsError = false;
        Show();
        try
        {
            var outcome = await _host.Plan.RefreshAsync();
            SetStatus(PlanText.RestoreLine(outcome, _host.Plan.Tier), isError: outcome == RefreshOutcome.StoreUnavailable);
        }
        catch
        {
            _activityPhase = PlanSettingsPhase.Idle;
            _statusMessage = null;
            _statusIsError = false;
            Show();
            throw;
        }
    }
}
