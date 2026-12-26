using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace AutomationPortal.App.Infrastructure;

/// <summary>Turns off a control that can't work right now and lets its tooltip say why.</summary>
public static class ReadOnlyUi
{
    /// <summary>Does nothing when <paramref name="reason"/> is null, so a caller can pass what the library says without asking first.</summary>
    public static void Disable(FrameworkElement element, string? reason)
    {
        if (reason is null) return;
        element.IsEnabled = false;
        element.ToolTip = reason;
        ToolTipService.SetShowOnDisabled(element, true);
        AutomationProperties.SetHelpText(element, reason);
    }

    /// <summary>For controls that stay on screen: turns it off with the reason, or on again with its own tooltip.</summary>
    public static void Set(FrameworkElement element, string? reason, string? tip)
    {
        element.IsEnabled = reason is null;
        element.ToolTip = reason ?? tip;
        ToolTipService.SetShowOnDisabled(element, true);
        AutomationProperties.SetHelpText(element, reason ?? tip ?? "");
    }
}
