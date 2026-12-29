using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.Core.Tests;

public sealed class Review314Tests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "AutomationPortal.App")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not find AutomationPortal repo root.");
    }

    [Fact]
    public void PowerPlanManager_control_off_does_not_offer_broken_open_settings_action()
    {
        var eval = PrerequisiteState.Evaluate(
            PrerequisiteStatus.ControlOff,
            detail: "Blurb.",
            fixDetail: "Turn on \"Allow links from other apps\" in Power Plan Manager.",
            canInstall: true,
            canOpen: false,
            canOpenSettings: false,
            canRetry: false);

        Assert.Equal(PrerequisiteStatus.ControlOff, eval.Status);
        Assert.Equal(PrerequisiteAction.None, eval.Action);

        string firstRun = File.ReadAllText(Path.Combine(FindRepoRoot(), "src", "AutomationPortal.App", "Logic", "FirstRun.cs"));
        Assert.DoesNotContain("canOpenSettings: hasOpen,", firstRun, StringComparison.Ordinal);
        Assert.Contains("SiblingStatus.ControlOff && string.Equals(appName, \"Power Plan Manager\"", firstRun, StringComparison.Ordinal);
    }
}
