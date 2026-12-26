using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using AutomationPortal.App.Dialogs;

namespace AutomationPortal.App.Infrastructure;

/// <summary>Opens a link, folder or other app through Windows, and says so when that didn't work.</summary>
public static class OpenOutside
{
    /// <returns>False when it didn't work (the person has been told).</returns>
    public static bool Link(string uri, Window? owner) => Start(new ProcessStartInfo(uri) { UseShellExecute = true }, owner);

    public static bool Folder(string path, Window? owner) => Try(() =>
    {
        Directory.CreateDirectory(path);
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
    }, owner);

    public static bool Start(ProcessStartInfo info, Window? owner) => Try(() => Process.Start(info)?.Dispose(), owner);

    private static bool Try(Action open, Window? owner)
    {
        try { open(); return true; }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            AppLog.Write("Couldn't open something outside the app: " + ex.Message);
            _ = Prompts.MessageAsync(owner, Strings.Get("OpenOutside_Failed"), ex.Message);
            return false;
        }
    }
}
