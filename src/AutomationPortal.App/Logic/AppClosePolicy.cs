namespace AutomationPortal.App.Logic;

/// <summary>What closing the main window should do.</summary>
public enum AppCloseAction { HideToTray, ExitApplication, AllowClose }

/// <summary>
/// Separates closing the main window (which hides to the tray when resident mode is active)
/// from explicit Tray -&gt; Exit (which always exits the entire application).
/// </summary>
public static class AppClosePolicy
{
    public static AppCloseAction DecideMainWindowClose(bool recycling, bool isExiting, bool keepRunningInTray)
    {
        if (recycling || isExiting) return AppCloseAction.AllowClose;
        return keepRunningInTray ? AppCloseAction.HideToTray : AppCloseAction.ExitApplication;
    }

    public static bool ShouldWakeMainWindow(bool isExiting, bool backgroundLaunch, bool openRequested) =>
        !isExiting && (!backgroundLaunch || openRequested);
}
