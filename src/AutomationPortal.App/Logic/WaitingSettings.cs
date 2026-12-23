using System.IO;
using AutomationPortal.Core;

namespace AutomationPortal.App.Logic;

/// <summary>The tries, every so often and at exit, to save changes that wait because settings.json couldn't be opened or written.</summary>
public static class WaitingSettings
{
    /// <summary>
    /// False when changes are still only in memory. After "Remove links and data" (<paramref name="dataRemoved"/>) nothing is tried: it would
    /// write a new settings.json into the folder that was just emptied.
    /// </summary>
    public static bool Save(ISettingsStore settings, bool dataRemoved) =>
        dataRemoved || settings is not JsonSettingsStore store || store.SaveWaiting();

    /// <summary>How long the first try waits, and every try while settings.json can't be opened.</summary>
    public static readonly TimeSpan FirstWait = TimeSpan.FromSeconds(10);
    /// <summary>The longest wait between two tries.</summary>
    public static readonly TimeSpan LongestWait = TimeSpan.FromMinutes(5);

    /// <summary>
    /// One try of the retry timer. Returns how long to wait for the next one, or null when the timer can stop: the file can be opened, and
    /// nothing waits any more. A file that can be read but not written may stay so for long (read-only, disk full), and each try writes to
    /// the disk, so those waits get longer.
    /// </summary>
    /// <param name="waited">The wait before this try.</param>
    public static TimeSpan? TryAgain(ISettingsStore settings, bool dataRemoved, TimeSpan waited)
    {
        if (dataRemoved) return null;
        var saved = Save(settings, dataRemoved);
        if (settings.Current.FileNotice == SettingsFileNotice.CantOpen) return FirstWait;
        if (saved) return null;
        return waited * 2 < LongestWait ? waited * 2 : LongestWait;
    }

    /// <summary>
    /// For a change that something else follows at once, or that only counts after a restart: it is made only if it can be saved now, so it
    /// can't come true later although the user was told that it failed. Returns null when it was saved, otherwise the reason why not.
    /// </summary>
    public static string? OnlyIfSaved(ISettingsStore settings, Action<AppSettings> change)
    {
        if (settings is not JsonSettingsStore store) { settings.Update(change); return null; }
        try { store.UpdateIfSaved(change); return null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Write("Settings: a change was not made, because it couldn't be saved: " + ex.Message);
            return settings.Current.FileNotice is SettingsFileNotice.NotSaved or SettingsFileNotice.NotSavedFromBackup ? Strings.Get("SettingsPage_File_CopyFailed") : ex.Message;
        }
    }

    /// <summary>
    /// For what the app notes by itself while it starts, and for a setting that only follows what Windows does already: a settings.json that
    /// can't be written must not stop that. The change counts for this
    /// run and stays in memory until a later save takes it along. False when it couldn't be saved.
    /// </summary>
    public static bool Note(ISettingsStore settings, Action<AppSettings> change)
    {
        try { settings.Update(change); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Write("Settings: a change couldn't be saved yet: " + ex.Message);
            return false;
        }
    }
}
