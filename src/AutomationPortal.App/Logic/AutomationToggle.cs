using AutomationPortal.Core;

namespace AutomationPortal.App.Logic;

/// <summary>Turns one automation on or off, as the Automations page and the day stream's switches do. Turning it on clears a pause the app made by itself.</summary>
public static class AutomationToggle
{
    public static void SetEnabled(IShortcutLibrary library, Automation automation, bool enabled)
    {
        var copy = (library.Automations.FirstOrDefault(x => x.Id == automation.Id) ?? automation).Clone();
        copy.Enabled = enabled;
        copy.PausedReason = null;
        library.SaveAutomation(copy);
    }
}
