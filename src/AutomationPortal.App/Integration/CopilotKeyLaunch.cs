using System.Diagnostics;
using AutomationPortal.Core;
using Microsoft.Win32;

namespace AutomationPortal.App.Integration;

/// <summary>Reads where Windows' Copilot key points and whether this start looks like the sign-in start, for <see cref="CopilotKey"/>.</summary>
internal static class CopilotKeyLaunch
{
    /// <summary>The AppUserModelId of this package's one application (Id "App" in the manifest), or null when unpackaged.</summary>
    public static string? OwnAumid => PackageIdentity.FamilyName is { } family ? family + "!App" : null;

    public static bool ShouldOpenQuickRun(LaunchCommand launch, bool enabled)
    {
        if (!enabled || !PackageIdentity.IsPackaged || !launch.IsEmpty) return false;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(CopilotKey.RegistryPath);
            return CopilotKey.ShouldOpenQuickRun(launch, enabled, StartedAtSignIn(), key?.GetValue("BrandedKeyChoiceType") as string,
                key?.GetValue("AppAumid") as string, OwnAumid);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>True when this process began within two minutes of Explorer, which means the quiet start when the user signed in.</summary>
    private static bool StartedAtSignIn()
    {
        try
        {
            using var me = Process.GetCurrentProcess();
            foreach (var p in Process.GetProcessesByName("explorer"))
                using (p)
                    if (me.StartTime - p.StartTime < TimeSpan.FromMinutes(2)) return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
        return false;
    }
}
