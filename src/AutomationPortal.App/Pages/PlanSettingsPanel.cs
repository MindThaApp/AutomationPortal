using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using AutomationPortal.App.Dialogs;
using AutomationPortal.App.Infrastructure;
using AutomationPortal.App.Logic;
using AutomationPortal.App.Services;
using Wpf.Ui.Controls;

namespace AutomationPortal.App.Pages;

/// <summary>
/// Settings › General: "Automation Portal Plus and Pro". The current plan, buy buttons with Store prices, and Restore purchases.
/// Not shown at all in builds without package identity (they are Pro and sell nothing).
/// </summary>
public sealed class PlanSettingsPanel : Border
{
    private readonly AppHost _host;
    private readonly System.Windows.Controls.TextBox _youHave;
    private readonly System.Windows.Controls.TextBox _overCap;
    private readonly WrapPanel _offers = new();
    private readonly Wpf.Ui.Controls.Button _restore;
    private readonly Border _catalogBanner;
    private readonly System.Windows.Controls.TextBox _catalogBannerText;
    private readonly System.Windows.Controls.TextBox _status;
    private PlanSettingsPhase _activityPhase = PlanSettingsPhase.Idle;
    private string? _statusMessage;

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
        stack.Children.Add(Ui.Text(Strings.Get("Plan_CardTitle"), size: 14));
        _youHave = Ui.SelectableText("", size: 13, brush: "DsTextSecondaryBrush", isTabStop: false);
        stack.Children.Add(_youHave);
        _overCap = Ui.SelectableText("", size: 13, brush: "DsTextSecondaryBrush", isTabStop: false);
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

        _catalogBannerText = Ui.SelectableText("", size: 13);
        _catalogBannerText.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetLiveSetting(_catalogBannerText, System.Windows.Automation.AutomationLiveSetting.Polite);
        _catalogBanner = new Border
        {
            Padding = new Thickness(12, 8, 8, 8),
            CornerRadius = AutomationPortal.Editor.Radius.Card,
            BorderThickness = new Thickness(1),
            Visibility = Visibility.Collapsed,
            Margin = new Thickness(0, 6, 0, 0),
        };
        _catalogBanner.SetResourceReference(Border.BackgroundProperty, "DsCardBrush");
        _catalogBanner.SetResourceReference(Border.BorderBrushProperty, "DsStrokeBrush");
        var bannerGrid = new Grid();
        bannerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bannerGrid.ColumnDefinitions.Add(new ColumnDefinition());
        bannerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var bannerIcon = new SymbolIcon(SymbolRegular.Info24) { FontSize = 18, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        bannerIcon.SetResourceReference(Control.ForegroundProperty, "DsAccentTextBrush");
        bannerGrid.Children.Add(bannerIcon);
        Grid.SetColumn(_catalogBannerText, 1);
        bannerGrid.Children.Add(_catalogBannerText);
        var bannerClose = new Wpf.Ui.Controls.Button
        {
            Appearance = ControlAppearance.Transparent,
            Icon = new SymbolIcon(SymbolRegular.Dismiss16),
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = Strings.Get("AutomationsPage_Dismiss_Tip"),
        };
        AutomationProperties.SetName(bannerClose, Strings.Get("AutomationsPage_Dismiss_Name"));
        bannerClose.Click += (_, _) => _catalogBanner.Visibility = Visibility.Collapsed;
        Grid.SetColumn(bannerClose, 2);
        bannerGrid.Children.Add(bannerClose);
        _catalogBanner.Child = bannerGrid;
        stack.Children.Add(_catalogBanner);

        _status = Ui.SelectableText("", size: 13, brush: "DsTextSecondaryBrush");
        _status.Visibility = Visibility.Collapsed;
        AutomationProperties.SetLiveSetting(_status, System.Windows.Automation.AutomationLiveSetting.Polite);
        stack.Children.Add(_status);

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
                SetStatus(Strings.Get(_host.Plan.StartTrial() ? "Trial_Started" : "Trial_StartFailed"));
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
            _catalogBannerText.Text = Strings.Get("Plan_CatalogUnavailable");
            _catalogBanner.Visibility = Visibility.Visible;
        }
        else
        {
            _catalogBanner.Visibility = Visibility.Collapsed;
            var statusLine = busyTip ?? state.StatusMessage ?? "";
            _status.Text = statusLine;
            _status.Visibility = string.IsNullOrEmpty(statusLine) ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    private void SetStatus(string? text)
    {
        _statusMessage = text;
        _activityPhase = string.IsNullOrWhiteSpace(text) ? PlanSettingsPhase.Idle : PlanSettingsPhase.StatusMessage;
        Show();
    }

    private async Task BuyAsync(StoreOffer offer)
    {
        if (_activityPhase is PlanSettingsPhase.OpeningStore or PlanSettingsPhase.CheckingPurchases) return;
        _activityPhase = PlanSettingsPhase.OpeningStore;
        _statusMessage = null;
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
                Show();
            }
            else
            {
                SetStatus(PlanText.PurchaseLine(reply));
            }
        }
        catch
        {
            _activityPhase = PlanSettingsPhase.Idle;
            _statusMessage = null;
            Show();
            throw;
        }
    }

    private async Task RestoreAsync()
    {
        if (_activityPhase is PlanSettingsPhase.OpeningStore or PlanSettingsPhase.CheckingPurchases) return;
        _activityPhase = PlanSettingsPhase.CheckingPurchases;
        _statusMessage = null;
        Show();
        try
        {
            var outcome = await _host.Plan.RefreshAsync();
            SetStatus(PlanText.RestoreLine(outcome, _host.Plan.Tier));
        }
        catch
        {
            _activityPhase = PlanSettingsPhase.Idle;
            _statusMessage = null;
            Show();
            throw;
        }
    }
}
