using System.IO;
using AutomationPortal.App.Logic;
using Xunit;

namespace AutomationPortal.App.Tests;

public class TrayExitAndCloseTests
{
    private static string Root()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "AutomationPortal.App"))) return dir.FullName;
        throw new InvalidOperationException("Repository root not found.");
    }

    [Theory]
    [InlineData(true, false, true, AppCloseAction.AllowClose)]
    [InlineData(true, false, false, AppCloseAction.AllowClose)]
    [InlineData(false, true, true, AppCloseAction.AllowClose)]
    [InlineData(false, true, false, AppCloseAction.AllowClose)]
    [InlineData(false, false, true, AppCloseAction.HideToTray)]
    [InlineData(false, false, false, AppCloseAction.ExitApplication)]
    public void MainWindow_close_policy_separates_tray_hide_from_exit(
        bool recycling, bool isExiting, bool keepRunningInTray, AppCloseAction expected)
    {
        Assert.Equal(expected, AppClosePolicy.DecideMainWindowClose(recycling, isExiting, keepRunningInTray));
    }

    [Theory]
    [InlineData(true, false, false, false)]
    [InlineData(true, false, true, false)]
    [InlineData(false, true, false, false)]
    [InlineData(false, true, true, true)]
    [InlineData(false, false, false, true)]
    public void Wake_policy_restores_window_unless_exiting_or_background_only(
        bool isExiting, bool backgroundLaunch, bool openRequested, bool expected)
    {
        Assert.Equal(expected, AppClosePolicy.ShouldWakeMainWindow(isExiting, backgroundLaunch, openRequested));
    }

    [Fact]
    public void AppHost_exit_stops_runners_closes_all_windows_and_disposes_tray()
    {
        var root = Root();
        var host = File.ReadAllText(Path.Combine(root, "src", "AutomationPortal.App", "AppHost.cs"));
        var app = File.ReadAllText(Path.Combine(root, "src", "AutomationPortal.App", "App.xaml.cs"));
        var mainWindow = File.ReadAllText(Path.Combine(root, "src", "AutomationPortal.App", "MainWindow.xaml.cs"));
        var launch = File.ReadAllText(Path.Combine(root, "src", "AutomationPortal.App", "AppHost.Launch.cs"));
        var editor = File.ReadAllText(Path.Combine(root, "src", "AutomationPortal.Editor", "ShortcutEditorWindow.xaml.cs"));
        var motion = File.ReadAllText(Path.Combine(root, "src", "AutomationPortal.App", "Infrastructure", "DialogMotion.cs"));
        var tray = File.ReadAllText(Path.Combine(root, "src", "AutomationPortal.App", "Shell", "TrayService.cs"));

        Assert.Contains("Runs.CancelAll()", host);
        Assert.Contains("_trialTimer?.Stop()", host);
        Assert.Contains("TriggerHost.Dispose()", host);
        Assert.Contains("ShortcutEditor.CloseAllForExit()", host);
        Assert.Contains("AppExitCoordinator.ConfirmExitAsync", host);
        Assert.Contains("ExitOnSystemShutdown", host);
        Assert.Contains("OnSessionEnding", app);
        Assert.Contains("ExitApplication", mainWindow);
        Assert.Contains("e.Cancel = true;", mainWindow);
        Assert.Contains("app.Windows.OfType<Window>()", host);
        Assert.Contains("Application.Current?.Shutdown()", host);
        Assert.Contains("ShowFromTray", host);
        Assert.Contains("ShowFromTray", launch);
        Assert.Contains("_forceClosing", editor);
        Assert.Contains("IsExiting", motion);
        Assert.Contains("TrayExitMenuItem", tray);
    }
}
