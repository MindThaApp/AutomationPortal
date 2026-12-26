using AutomationPortal.Core;

namespace AutomationPortal.App.Logic;

/// <summary>
/// The person's choice of a library, in Settings and when the library folder isn't where it was. A restart follows, so the choice is made
/// only when it can be saved now: otherwise it would be forgotten, or come true at a later start although the person read that it failed.
/// Each returns null when it was saved, otherwise the reason why not; then nothing has changed.
/// </summary>
internal static class LibraryChoice
{
    /// <summary>A library that is there already. Its automations never start on their own: the person turns them on after looking at them.</summary>
    public static string? TakeOver(ISettingsStore settings, string folder) => WaitingSettings.OnlyIfSaved(settings, s =>
    {
        s.LibraryFolder = folder;
        s.LibraryUnknown = SettingsLoadProblem.None;
        s.AutomationsPaused = true;
        s.AutomationsPausedUntil = null;   // an earlier "pause for an hour" must not end this one
    });

    /// <summary>A new, empty library.</summary>
    public static string? Use(ISettingsStore settings, string folder) => WaitingSettings.OnlyIfSaved(settings, s =>
    {
        s.LibraryFolder = folder;
        s.LibraryUnknown = SettingsLoadProblem.None;
    });
}
