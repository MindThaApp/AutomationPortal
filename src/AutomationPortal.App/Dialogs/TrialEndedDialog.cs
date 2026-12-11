using System.Windows;
using System.Windows.Controls;
using AutomationPortal.App.Infrastructure;
using AutomationPortal.App.Logic;

namespace AutomationPortal.App.Dialogs;

/// <summary>
/// The one summary after the Pro trial ends: what stopped, what stays. Nothing the person made is changed; only making new things
/// goes back to the plan's limits. Shown inline in the main window (not a pop-up window); Esc closes it.
/// </summary>
public static class TrialEndedDialog
{
    public static Task ShowAsync(AppHost host, Window? owner)
    {
        var body = new StackPanel();
        var cap = TierRules.ShortcutCap(host.Plan.Tier) ?? TierRules.FreeShortcuts;
        body.Children.Add(Ui.Text(Strings.Format("Trial_EndedStopped", cap), size: 14));
        var stays = Ui.Text(Strings.Get("Trial_EndedStays"), size: 14);
        stays.Margin = new Thickness(0, 10, 0, 0);
        body.Children.Add(stays);

        var canBuy = host.Plan.SellsAddOns && host.Plan.Offers.Count > 0;
        return InlineOffers.ShowAsync(host, owner, Strings.Get("Trial_EndedTitle"), body, Strings.Get("Trial_Ok"),
            canBuy ? Strings.Get("Plan_GetPro") : null,
            canBuy ? () => _ = UpgradeDialog.ShowAsync(host, owner, UpgradeReason.Shortcuts) : null);
    }
}