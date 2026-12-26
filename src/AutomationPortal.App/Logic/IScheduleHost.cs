using System.Windows;
using AutomationPortal.Core;

namespace AutomationPortal.App.Logic;

/// <summary>
/// What the schedule card needs from the app: the settings (paused or not), the library (the shortcut and the automations), whether the
/// plan allows another automation, and the two actions it can offer (resume, see plans). <see cref="AppHost"/> is the real one; tests
/// bring their own so the drop can be checked without starting the app.
/// </summary>
public interface IScheduleHost
{
    ISettingsStore Settings { get; }
    IShortcutLibrary Library { get; }
    bool CanAddAutomation { get; }
    void ResumeAutomations();
    bool AllowNewAutomation(Window? owner);
}
