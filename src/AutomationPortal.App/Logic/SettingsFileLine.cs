using AutomationPortal.Core;

namespace AutomationPortal.App.Logic;

/// <summary>The line at the top of Settings about the settings file itself; null when there is nothing to say.</summary>
public static class SettingsFileLine
{
    public static string? For(SettingsFileNotice notice) => notice switch
    {
        SettingsFileNotice.NotSaved => Strings.Get("SettingsPage_File_NotSaved"),
        SettingsFileNotice.FromBackup => Strings.Get("SettingsPage_File_FromBackup"),
        SettingsFileNotice.DamagedFromBackup => Strings.Get("SettingsPage_File_DamagedFromBackup"),
        SettingsFileNotice.NotSavedFromBackup => Strings.Get("SettingsPage_File_NotSavedFromBackup"),
        SettingsFileNotice.CantOpen => Strings.Get("SettingsPage_File_CantOpen"),
        SettingsFileNotice.Defaults => Strings.Get("SettingsPage_File_Defaults"),
        SettingsFileNotice.DamagedInPart => Strings.Get("SettingsPage_File_DamagedInPart"),
        _ => null,
    };
}
