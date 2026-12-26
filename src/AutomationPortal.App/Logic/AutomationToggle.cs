using AutomationPortal.Core;

namespace AutomationPortal.App.Logic;

/// <summary>Turns one automation on or off, as the Automations page and the day stream's switches do. Turning it on clears a pause the app made by itself.</summary>
public static class AutomationToggle
{
    public static void SetEnabled(IShortcutLibrary library, Automation automation, bool enabled)
    {
        // One that was deleted meanwhile must not come back because its switch was still on screen.
        if (library.Automations.FirstOrDefault(x => x.Id == automation.Id) is not { } latest) return;
        var copy = latest.Clone();
        copy.Enabled = enabled;
        copy.PausedReason = null;
        library.SaveAutomation(copy, basedOn: latest, keepOther: false);
    }
}
