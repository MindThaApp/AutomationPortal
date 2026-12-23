using AutomationPortal.Core;

namespace AutomationPortal.App.Logic;

/// <summary>The tries, every few seconds and at exit, to save changes that wait because settings.json couldn't be opened or written.</summary>
public static class WaitingSettings
{
    /// <summary>
    /// False when changes are still only in memory. After "Remove links and data" (<paramref name="dataRemoved"/>) nothing is tried: it would
    /// write a new settings.json into the folder that was just emptied.
    /// </summary>
    public static bool Save(ISettingsStore settings, bool dataRemoved) =>
        dataRemoved || settings is not JsonSettingsStore store || store.SaveWaiting();
}
