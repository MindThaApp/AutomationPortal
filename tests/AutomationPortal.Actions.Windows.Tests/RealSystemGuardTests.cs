using AutomationPortal.Actions.Windows.Devices;
using AutomationPortal.Actions.Windows.Screen;
using AutomationPortal.Core;
using AutomationPortal.Core.Testing;
using AutomationPortal.TestSupport;

namespace AutomationPortal.Actions.Windows.Tests;

/// <summary>Actions that would change the real PC are refused in a test run before they do anything.</summary>
public class RealSystemGuardTests
{
    [Fact]
    public async Task Colours_wallpaper_and_emptying_the_bin_are_refused()
    {
        using var host = new TestHost();
        Assert.True(RealDataGuard.IsOn);   // checked first: without the guard the next lines would change the PC
        await Refusals.ThrowsAsync<RealDataAccessException>(() => ActionTestHarness.RunAsync(host, new SetThemeAction()));
        await Refusals.ThrowsAsync<RealDataAccessException>(() => ActionTestHarness.RunAsync(host, new SetWallpaperAction()));
        await Refusals.ThrowsAsync<RealDataAccessException>(() => ActionTestHarness.RunAsync(host, new EmptyRecycleBinAction(), ("askFirst", false)));
    }

    [Fact]
    public async Task Locking_and_turning_off_the_screen_are_refused()
    {
        using var host = new TestHost();
        Assert.True(RealDataGuard.IsOn);   // checked first: without the guard the next lines would lock the PC
        await Refusals.ThrowsAsync<RealDataAccessException>(() => ActionTestHarness.RunAsync(host, new LockPcAction()));
        await Refusals.ThrowsAsync<RealDataAccessException>(() => ActionTestHarness.RunAsync(host, new TurnOffScreenAction()));
    }

    [Fact]
    public async Task Sleep_is_refused_even_after_the_user_said_yes()
    {
        using var host = new TestHost();
        Assert.True(RealDataGuard.IsOn);   // checked first: without the guard the next lines would put the PC to sleep
        host.UI.Enqueue(true);
        await Refusals.ThrowsAsync<RealDataAccessException>(() => ActionTestHarness.RunAsync(host, new SleepAction(), ("askFirst", true)));
        Assert.Equal(new[] { "alert" }, host.UI.Calls);
    }

    [Theory]
    [InlineData("shutdown")]
    [InlineData("restart")]
    [InlineData("signout")]
    [InlineData("hibernate")]
    public async Task Power_actions_are_refused_even_after_the_user_said_yes(string kind)
    {
        using var host = new TestHost();
        Assert.True(RealDataGuard.IsOn);   // checked first: without the guard the next lines would end the session
        host.UI.Enqueue(true);
        await Refusals.ThrowsAsync<RealDataAccessException>(() => ActionTestHarness.RunAsync(host, new PowerAction(), ("action", ParamValue.Choice(kind))));
        Assert.Equal(new[] { "alert" }, host.UI.Calls);
    }

    [Fact]
    public void The_real_screenshots_folder_is_refused() => Refusals.Throws<RealDataAccessException>(() => ScreenCapture.ScreenshotsFolder());
}
