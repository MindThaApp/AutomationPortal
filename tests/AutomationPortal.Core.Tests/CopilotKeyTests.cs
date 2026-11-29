using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.Core.Tests;

public class CopilotKeyTests
{
    private const string Me = "Pkg_abc!App";
    private static readonly LaunchCommand Plain = LaunchArguments.Parse(Array.Empty<string>());

    [Fact] public void Plain_launch_with_this_app_chosen_opens_quick_run() =>
        Assert.True(CopilotKey.ShouldOpenQuickRun(Plain, true, false, "App", Me.ToLowerInvariant(), Me));

    [Theory]
    [InlineData("Search", Me)]
    [InlineData("AppEnforcedByPolicy", Me)]
    [InlineData("App", "Other_x!App")]
    [InlineData("App", null)]
    [InlineData(null, Me)]
    public void Other_choices_do_nothing(string? choice, string? aumid) =>
        Assert.False(CopilotKey.ShouldOpenQuickRun(Plain, true, false, choice, aumid, Me));

    [Fact] public void Turned_off_sign_in_start_or_unpackaged_do_nothing()
    {
        Assert.False(CopilotKey.ShouldOpenQuickRun(Plain, false, false, "App", Me, Me));
        Assert.False(CopilotKey.ShouldOpenQuickRun(Plain, true, true, "App", Me, Me));
        Assert.False(CopilotKey.ShouldOpenQuickRun(Plain, true, false, "App", Me, null));
    }

    [Fact] public void Launches_with_a_request_or_background_do_nothing()
    {
        Assert.False(CopilotKey.ShouldOpenQuickRun(LaunchArguments.Parse(new[] { "--background" }), true, false, "App", Me, Me));
        Assert.False(CopilotKey.ShouldOpenQuickRun(LaunchArguments.Parse(new[] { "--run", "X" }), true, false, "App", Me, Me));
    }
}
