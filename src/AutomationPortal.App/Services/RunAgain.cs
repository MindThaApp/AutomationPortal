using System.Windows;
using AutomationPortal.Core;

namespace AutomationPortal.App.Services;

/// <summary>"Run again" for a past run, shared by Run History and the day stream: shortcuts that take files ask for them first.</summary>
public static class RunAgain
{
    public static async Task RunAsync(AppHost host, Window? owner, Guid shortcutId, bool askForFiles = false)
    {
        if (host.Library.GetById(shortcutId) is not { } s) return;
        ContentValue? input = null;
        if (askForFiles)
        {
            var chosen = PickerHost.Current.Pick(new PickRequest(PickKind.OpenFiles, "Choose the files to run \"" + s.Name + "\" on", Owner: owner));
            if (chosen is not { Count: > 0 }) return;
            input = ContentValue.Files(chosen);
        }
        try { await host.Runs.RunAsync(s, input, RunSource.Library); }
        catch (Exception ex) { AppLog.Write("Run again failed: " + ex.Message); }
    }
}
