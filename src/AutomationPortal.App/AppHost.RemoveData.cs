using System.IO;
using AutomationPortal.App.Integration;
using AutomationPortal.Core;

namespace AutomationPortal.App;

public sealed partial class AppHost
{
    /// <summary>
    /// Removes the shortcuts, Start menu entries, right-click items and file type this app added. Nothing of the user's is touched.
    /// Keeps the app from putting them back while it keeps running.
    /// </summary>
    public void RemoveLinks()
    {
        if (Shell is WindowsShellIntegration w) w.Suspended = true;
        Shell.UnregisterAll();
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
        DataRemovalResult result;
        try
        {
            var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            if (string.IsNullOrWhiteSpace(docs))
            {
                if (Shell is WindowsShellIntegration w0) w0.Suspended = false;
                return new DataRemovalResult(null, 0, 0, Array.Empty<string>(), new[] { "Windows didn't say where your Documents folder is, so there is nowhere to put the backup. Nothing was removed." });
            }
            result = DataRemoval.BackupAndRemove(Paths, docs, DateTime.Now);
        }
        catch (Exception ex)
        {
            if (Shell is WindowsShellIntegration w1) w1.Suspended = false;
            return new DataRemovalResult(null, 0, 0, Array.Empty<string>(), new[] { $"Something unexpected went wrong ({ex.Message}). Check the Documents folder for a backup, and look at what is still in the app's data folder before trying again." });
        }
        if (result.Completed)
        {
            try { Shell.UnregisterAll(); }
            catch (Exception ex) { AppLog.Write("Remove links: " + ex.Message); }
        }
        else if (Shell is WindowsShellIntegration w2) w2.Suspended = false;
        return result;
    }

    /// <summary>
    /// Ends the process at once, without the usual save-on-close, so nothing is written back into the data that was just removed.
    /// </summary>
    public void ExitWithoutSaving() => Environment.Exit(0);
}
