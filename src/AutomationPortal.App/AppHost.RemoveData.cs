using System.IO;
using AutomationPortal.Core;

namespace AutomationPortal.App;

public sealed partial class AppHost
{
    /// <summary>Removes the shortcuts, Start menu entries, right-click items and file type this app added. Nothing of the user's is touched.</summary>
    public void RemoveLinks() => Shell.UnregisterAll();

    /// <summary>
    /// "Remove links and data": removes the links, then copies the app's data into a new folder in Documents, checks it and only then removes the originals.
    /// See <see cref="DataRemoval"/>. The caller closes the app afterwards.
    /// </summary>
    public DataRemovalResult RemoveLinksAndData()
    {
        RemoveLinks();
        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        return DataRemoval.BackupAndRemove(Paths, docs, DateTime.Now);
    }
}
