using System.IO;
using AutomationPortal.Core;

namespace AutomationPortal.App.Logic;

/// <summary>What to do once settings that couldn't be read at start can be read.</summary>
internal static class LibraryStart
{
    public enum Next { Wait, UseLibrary, Restart }

    /// <param name="inUse">The folders the app was started with.</param>
    /// <param name="wanted">The folders the settings name now.</param>
    public static Next After(bool settingsReadable, AutomationPortalPaths inUse, AutomationPortalPaths wanted)
    {
        if (!settingsReadable) return Next.Wait;
        static string Full(AutomationPortalPaths p) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p.LibraryFolder));
        return wanted.SettingsProblem == SettingsLoadProblem.None && string.Equals(Full(inUse), Full(wanted), StringComparison.OrdinalIgnoreCase) ? Next.UseLibrary : Next.Restart;
    }
}
