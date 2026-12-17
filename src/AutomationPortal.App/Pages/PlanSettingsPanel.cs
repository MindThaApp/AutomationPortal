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
    private readonly TextBlock _youHave;
    private readonly TextBlock _overCap;
    private readonly StackPanel _offers = new();
    private readonly Wpf.Ui.Controls.Button _restore;
    private readonly Wpf.Ui.Controls.InfoBar _catalogBanner;
    private readonly TextBlock _status;
    private PlanSettingsBusyKind _busy = PlanSettingsBusyKind.None;
    private bool _catalogUnavailable;
    private string? _feedbackMessage;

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
        _youHave = Ui.Text("", secondary: true, size: 12);
        stack.Children.Add(_youHave);
        _overCap = Ui.Text("", secondary: true, size: 12);
        stack.Children.Add(_overCap);
        _offers.Margin = new Thickness(0, 8, 0, 0);
        stack.Children.Add(_offers);

        _restore = new Wpf.Ui.Controls.Button
        {
            Content = Strings.Get("Plan_RestorePurchases"), Appearance = ControlAppearance.Transparent, Icon = new SymbolIcon(SymbolRegular.ArrowClockwise24),
            ToolTip = Strings.Get("Plan_RestoreTip"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-8, 2, 0, 0),
        };
        AutomationProperties.SetName(_restore, Strings.Get("Plan_RestorePurchases"));
        _restore.Click += async (_, _) => await RestoreAsync();
        stack.Children.Add(_restore);

        _catalogBanner = new Wpf.Ui.Controls.InfoBar
        {
            Severity = InfoBarSeverity.Informational,
            IsClosable = true,
            IsOpen = false,
            Visibility = Visibility.Collapsed,
            Margin = new Thickness(0, 6, 0, 0),
        };
        AutomationProperties.SetLiveSetting(_catalogBanner, System.Windows.Automation.AutomationLiveSetting.Polite);
        stack.Children.Add(_catalogBanner);

        _status = Ui.Text("", secondary: true, size: 12);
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
        var view = PlanSettingsStateModel.Evaluate(new PlanSettingsInput(
            SellsAddOns: plan.SellsAddOns,
            Tier: plan.Tier,
            TrialDaysLeft: plan.TrialDaysLeft,
            ShortcutCap: plan.ShortcutCap,
            ShortcutCount: _host.Library.All.Count,
            CanStartTrial: plan.CanStartTrial,
            Offers: plan.Offers,
            PriceOf: plan.PriceOf,
            Busy: _busy,
            CatalogUnavailable: _catalogUnavailable,
            FeedbackMessage: _feedbackMessage));

        Visibility = view.IsVisible ? Visibility.Visible : Visibility.Collapsed;
        if (!view.IsVisible) return;

        _youHave.Text = view.YouHaveLine;
        _overCap.Text = view.OverCapLine ?? "";
        _overCap.Visibility = view.ShowOverCap ? Visibility.Visible : Visibility.Collapsed;

        _offers.Children.Clear();
        if (view.ShowTrialAction)
        {
            var trialRow = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            var start = new Wpf.Ui.Controls.Button { Content = Strings.Get("Trial_StartButton"), Appearance = ControlAppearance.Primary, MinWidth = 160, IsEnabled = view.CanStartTrialAction };
            AutomationProperties.SetName(start, Strings.Get("Trial_StartButton").Replace("_", ""));
            start.Click += (_, _) => { Say(Strings.Get(_host.Plan.StartTrial() ? "Trial_Started" : "Trial_StartFailed")); Show(); };
            trialRow.Children.Add(start);
            trialRow.Children.Add(Ui.Text(Strings.Get("Trial_StartNote"), secondary: true, size: 12));
            _offers.Children.Add(trialRow);
        }
        foreach (var offer in view.OfferItems)
        {
            var row = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
            row.Children.Add(Ui.Text(offer.Blurb, secondary: true, size: 12));
            var buy = new Wpf.Ui.Controls.Button
            {
                Content = offer.BuyLabel, Appearance = offer.IsPrimaryAppearance ? ControlAppearance.Primary : ControlAppearance.Secondary,
                Margin = new Thickness(0, 4, 0, 0), MinWidth = 160, IsEnabled = offer.IsEnabled,
            };
            AutomationProperties.SetName(buy, offer.BuyLabel);
            var targetOffer = offer.Offer;
            buy.Click += async (_, _) => await BuyAsync(targetOffer);
            row.Children.Add(buy);
            _offers.Children.Add(row);
        }
        _offers.Visibility = view.ShowOffersSection ? Visibility.Visible : Visibility.Collapsed;
        _restore.IsEnabled = view.CanRestore;

        _catalogBanner.Message = view.CatalogBannerMessage ?? "";
        _catalogBanner.Visibility = view.ShowCatalogBanner ? Visibility.Visible : Visibility.Collapsed;
        _catalogBanner.IsOpen = view.ShowCatalogBanner;

        _status.Text = view.FeedbackLine ?? "";
        _status.Visibility = view.ShowFeedbackLine ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Say(string? text)
    {
        _catalogUnavailable = false;
        _feedbackMessage = text;
        Show();
    }

    private async Task BuyAsync(StoreOffer offer)
    {
        if (_busy != PlanSettingsBusyKind.None) return;
        _busy = PlanSettingsBusyKind.Buying;
        _catalogUnavailable = false;
        _feedbackMessage = null;
        Show();
        try
        {
            var owner = Window.GetWindow(this);
            var handle = owner is null ? IntPtr.Zero : new WindowInteropHelper(owner).Handle;
            var reply = await _host.Plan.BuyAsync(offer, handle);
            if (reply.Status == PurchaseStatus.CatalogUnavailable)
            {
                _catalogUnavailable = true;
                _feedbackMessage = null;
            }
            else
            {
                _catalogUnavailable = false;
                _feedbackMessage = PlanText.PurchaseLine(reply);
            }
        }
        finally
        {
            _busy = PlanSettingsBusyKind.None;
            Show();
        }
    }

    private async Task RestoreAsync()
    {
        if (_busy != PlanSettingsBusyKind.None) return;
        _busy = PlanSettingsBusyKind.Restoring;
        _catalogUnavailable = false;
        _feedbackMessage = null;
        Show();
        try
        {
            var outcome = await _host.Plan.RefreshAsync();
            _feedbackMessage = PlanText.RestoreLine(outcome, _host.Plan.Tier);
        }
        finally
        {
            _busy = PlanSettingsBusyKind.None;
            Show();
        }
    }
}
