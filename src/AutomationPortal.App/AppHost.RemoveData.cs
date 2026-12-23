using System.IO;
using AutomationPortal.App.Integration;
using AutomationPortal.Core;

namespace AutomationPortal.App;

public sealed partial class AppHost
{
    /// <summary>
    /// Removes the shortcuts, Start menu entries, right-click items and file type this app added. Nothing of the user's is touched.
    /// Keeps the app from putting them back while it keeps running. Throws, and removes nothing, when that can't be saved.
    /// </summary>
    public void RemoveLinks()
    {
        SaveLinksOff(true);   // lasts across restarts until the user puts the links back
        if (Shell is WindowsShellIntegration w) w.Suspended = true;
        // Start with Windows is not a link: keep it as the user had it.
        var startWithWindows = Shell.IsStartWithWindowsEnabled;
        Shell.UnregisterAll();
        if (startWithWindows)
        {
            try { Shell.SetStartWithWindows(true); }
            catch (Exception ex) { AppLog.Write("Remove links: couldn't keep Start with Windows on: " + ex.Message); }
        }
    }

    private void SaveLinksOff(bool off)
    {
        if (Logic.WaitingSettings.OnlyIfSaved(Settings, s => s.ShellLinksOff = off) is { } why)
            throw new IOException(Strings.Format("SettingsPage_LinksNotChanged", why));
    }

    /// <summary>"Remove links and data" has completed, so changes that still wait must not write a new settings.json. Ends when the user puts the links back.</summary>
    private volatile bool _dataRemoved;

    /// <summary>"Remove links and data" is at work: a try to save what waits would write files it is taking away.</summary>
    private volatile bool _removingData;

    /// <summary>True after "Remove links", until the user puts them back.</summary>
    public bool LinksAreOff => Settings.Current.ShellLinksOff;

    /// <summary>
    /// Turns links, the file type, the right-click menu and Send to back on, as if the app had just been installed. Throws, and changes nothing,
    /// when that can't be saved.
    /// </summary>
    public void RestoreLinks()
    {
        SaveLinksOff(false);
        _dataRemoved = false;   // the app is in use again
        if (Shell is WindowsShellIntegration w) w.Suspended = false;
        Shell.EnsureRegistered();
        Shell.Sync(Library.All);
    }

    /// <summary>
    /// "Remove links and data": first copies the app's data into a new folder in Documents, checks it and removes the originals,
    /// and only when that worked removes the links too. See <see cref="DataRemoval"/>. The caller closes the app with
    /// <see cref="ExitWithoutSaving"/> afterwards. Runs on the calling thread: call it from a background thread.
    /// </summary>
    public DataRemovalResult RemoveLinksAndData()
    {
        // Nothing may put links back or write files while this runs.
        if (Shell is WindowsShellIntegration w) w.Suspended = true;
        _removingData = true;
        _settingsRetry?.Stop();
        // Nothing may start while the data is being taken away. The previous state is put back if this does not complete.
        var wasPaused = (Settings.Current.AutomationsPaused, Settings.Current.AutomationsPausedUntil);
        void Undo()
        {
            _dataRemoved = false;
            if (Shell is WindowsShellIntegration wu) wu.Suspended = Settings.Current.ShellLinksOff;
            try { Settings.Update(s => (s.AutomationsPaused, s.AutomationsPausedUntil) = wasPaused); }
            catch (Exception ex) { AppLog.Write("Remove data: couldn't restore the automation pause: " + ex.Message); }
            _removingData = false;
            StartSettingsRetry();   // stops by itself when there is nothing left to try
        }
        // The state to go back to is noted in here, so it is the one in the file if this is made again on a file that couldn't be opened before.
        try { Settings.Update(s => { wasPaused = (s.AutomationsPaused, s.AutomationsPausedUntil); s.AutomationsPaused = true; s.AutomationsPausedUntil = null; }); }
        catch (Exception ex) { Undo(); return new DataRemovalResult(null, 0, 0, Array.Empty<string>(), new[] { $"Couldn't pause your automations first ({ex.Message}). Nothing was removed." }); }
        DataRemovalResult result;
        try
        {
            var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            if (string.IsNullOrWhiteSpace(docs))
            {
                Undo();
                return new DataRemovalResult(null, 0, 0, Array.Empty<string>(), new[] { "Windows didn't say where your Documents folder is, so there is nowhere to put the backup. Nothing was removed." });
            }
            result = DataRemoval.BackupAndRemove(Paths, docs, DateTime.Now);
        }
        catch (Exception ex)
        {
            Undo();
            return new DataRemovalResult(null, 0, 0, Array.Empty<string>(), new[] { $"Something unexpected went wrong ({ex.Message}). Check the Documents folder for a backup, and look at what is still in the app's data folder before trying again." });
        }
        if (result.Completed)
        {
            _dataRemoved = true;
            _removingData = false;
            try { Shell.UnregisterAll(); }
            catch (Exception ex) { AppLog.Write("Remove links: " + ex.Message); }
        }
        else Undo();
        return result;
    }

    /// <summary>
    /// Ends the process at once, without the usual save-on-close, so nothing is written back into the data that was just removed.
    /// </summary>
    public void ExitWithoutSaving() => Environment.Exit(0);
}
