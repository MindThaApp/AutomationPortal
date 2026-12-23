using System.IO;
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

    /// <summary>
    /// For what the app notes by itself while it starts: a settings.json that can't be written must not stop that. The change counts for this
    /// run and stays in memory until a later save takes it along.
    /// </summary>
    public static void Note(ISettingsStore settings, Action<AppSettings> change)
    {
        try { settings.Update(change); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Write("Settings: a change made at the start couldn't be saved yet: " + ex.Message);
        }
    }
}
