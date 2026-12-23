using System.IO;
using System.Windows;
using AutomationPortal.App.Dialogs;
using AutomationPortal.Core;

namespace AutomationPortal.App.Services;

/// <summary>What a person can do when the library folder isn't where it was: use another folder that holds a library, or start a new one. Nothing old is changed or deleted.</summary>
public static class LibraryRecovery
{
    /// <summary>True when the folder holds a library. Anything else is not taken for one: it would look like an empty library.</summary>
    internal static bool HoldsLibrary(string folder) => AutomationPortalPaths.HoldsLibrary(folder);

    /// <summary>
    /// Where a new library goes: a folder in the app's own data that holds nothing yet, which is the default one when that is gone or empty.
    /// Never a missing place the person chose: a drive that comes back would hide it, or the two would mix.
    /// </summary>
    internal static string NewFolder(AutomationPortalPaths paths) => paths.NewLibraryFolder();

    public static async Task UseFolderAsync(AppHost host, Window? owner, string folder)
    {
        folder = Path.GetFullPath(folder);
        if (!UserFolders.IsInsideRoot(folder)) return;   // a test run never leaves its own root
        var onlyLists = AutomationPortalPaths.HoldsOnlyLists(folder);
        if (!HoldsLibrary(folder) && !onlyLists)
        {
            await Prompts.MessageAsync(owner, Strings.Get("LibraryPage_Missing_Choose"), Strings.Format("LibraryPage_Missing_NoLibrary", folder));
            return;
        }
        if (await CantSaveSettingsAsync(host, owner)) return;
        if (onlyLists && !await ConfirmAnywayAsync(owner, folder)) return;
        if (!await Prompts.ConfirmAsync(owner, Strings.Get("LibraryPage_Missing_Choose"), Strings.Format("LibraryPage_Missing_Choose_Message", folder), Strings.Get("LibraryPage_Missing_Choose_Ok"))) return;
        // As in Settings: automations of a library that is taken over never start on their own.
        host.Restart(
            beforeRestart: () =>
            {
                if (onlyLists) Directory.CreateDirectory(Path.Combine(folder, "shortcuts"));
                host.Settings.Update(s => { s.LibraryFolder = folder; s.LibraryUnknown = SettingsLoadProblem.None; s.AutomationsPaused = true; });
            },
            commitErrorTitle: Strings.Get("LibraryPage_NotReady_Title"),
            restartNote: Strings.Get("AppExit_RestartForLibraryNote"),
            onCancelled: () => _ = Prompts.MessageAsync(owner, Strings.Get("LibraryPage_Missing_Choose"), Strings.Get("SettingsPage_LibraryUnchanged")));
    }

    /// <summary>The library folder has lists in it but no "shortcuts": the person says it is all there, so the missing folder is made and the library opened.</summary>
    public static async Task UseAnywayAsync(AppHost host, Window? owner)
    {
        if (await ConfirmAnywayAsync(owner, host.Paths.LibraryFolder)) await MakeShortcutsAsync(owner, host.LibraryStore.CreateLibraryFolder);
    }

    private static Task<bool> ConfirmAnywayAsync(Window? owner, string folder) =>
        Prompts.ConfirmAsync(owner, Strings.Get("LibraryPage_NotReady_UseAnyway"), Strings.Format("LibraryPage_NotReady_UseAnyway_Message", folder), Strings.Get("LibraryPage_NotReady_UseAnyway"), cancelIsDefault: true);

    private static async Task<bool> MakeShortcutsAsync(Window? owner, Action make)
    {
        try { make(); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or LibraryException)
        {
            await Prompts.MessageAsync(owner, Strings.Get("LibraryPage_NotReady_Title"), ex.Message);
            return false;
        }
    }

    public static async Task StartNewAsync(AppHost host, Window? owner)
    {
        var folder = NewFolder(host.Paths);
        // The place this app looks in already: then nothing has to be remembered.
        var here = host.Paths.SettingsProblem == SettingsLoadProblem.None && string.Equals(Path.GetFullPath(folder), Path.GetFullPath(host.Paths.LibraryFolder), StringComparison.OrdinalIgnoreCase);
        if (!here && await CantSaveSettingsAsync(host, owner)) return;
        if (!await Prompts.ConfirmAsync(owner, Strings.Get("LibraryPage_Missing_New_Title"), Strings.Format("LibraryPage_Missing_New_Message", folder), Strings.Get("LibraryPage_Missing_New_Ok"), cancelIsDefault: true)) return;
        // The old folder may have come back while the question was open.
        if (host.Paths.SettingsProblem == SettingsLoadProblem.None && HoldsLibrary(host.Paths.LibraryFolder)) { host.LibraryStore.Reload(); return; }
        if (here)
        {
            await MakeShortcutsAsync(owner, host.LibraryStore.CreateLibraryFolder);
            return;
        }
        host.Restart(
            beforeRestart: () =>
            {
                Directory.CreateDirectory(Path.Combine(folder, "shortcuts"));
                host.Settings.Update(s => { s.LibraryFolder = folder; s.LibraryUnknown = SettingsLoadProblem.None; });
            },
            commitErrorTitle: Strings.Get("LibraryPage_Missing_New_Title"),
            restartNote: Strings.Get("AppExit_RestartForLibraryNote"),
            onCancelled: () => _ = Prompts.MessageAsync(owner, Strings.Get("LibraryPage_Missing_New_Title"), Strings.Get("SettingsPage_LibraryUnchanged")));
    }

    /// <summary>With settings that can't be saved the choice would be forgotten by the restart: say so instead.</summary>
    private static async Task<bool> CantSaveSettingsAsync(AppHost host, Window? owner)
    {
        if (host.Settings.LoadProblem is not (SettingsLoadProblem.CantRead or SettingsLoadProblem.NewerVersion)) return false;
        await Prompts.MessageAsync(owner, Strings.Get("LibraryPage_NotReady_Title"), host.Settings.LoadError ?? "");
        return true;
    }
}
