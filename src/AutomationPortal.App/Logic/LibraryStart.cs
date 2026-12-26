using System.IO;
using AutomationPortal.Core;

namespace AutomationPortal.App.Logic;

/// <summary>What to do once settings that couldn't be read at start were looked at again.</summary>
internal static class LibraryStart
{
    /// <summary>Handed to the copy an automatic restart starts, and to every one after it: the app restarts by itself only once, then it waits for the person.</summary>
    public const string RestartedSwitch = "--settings-restarted";

    public enum Next { Wait, UseLibrary, Restart }

    /// <param name="inUse">The folders the app was started with.</param>
    /// <param name="wanted">The folders the settings name now.</param>
    /// <param name="byPerson">True when the person asked for it: that may restart again.</param>
    public static Next After(AutomationPortalPaths inUse, AutomationPortalPaths wanted, bool byPerson, IEnumerable<string> args)
    {
        static string Full(AutomationPortalPaths p) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p.LibraryFolder));
        if (wanted.SettingsProblem == SettingsLoadProblem.None && string.Equals(Full(inUse), Full(wanted), StringComparison.OrdinalIgnoreCase)) return Next.UseLibrary;
        // Nothing would be different after a restart.
        if (wanted.SettingsProblem != SettingsLoadProblem.None && wanted.SettingsProblem == inUse.SettingsProblem) return Next.Wait;
        return byPerson || !args.Contains(RestartedSwitch, StringComparer.OrdinalIgnoreCase) ? Next.Restart : Next.Wait;
    }

    /// <summary>The command line for the new copy.</summary>
    public static IReadOnlyList<string> RestartArgs(IEnumerable<string> args, bool automatic)
    {
        var next = args.Where(a => a != "--unregister").ToList();
        if (automatic && !next.Contains(RestartedSwitch, StringComparer.OrdinalIgnoreCase)) next.Add(RestartedSwitch);
        return next;
    }
}
