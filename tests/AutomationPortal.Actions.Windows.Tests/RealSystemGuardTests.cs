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
    public void The_real_screenshots_folder_is_refused() => Refusals.Throws<RealDataAccessException>(() => ScreenCapture.ScreenshotsFolder());
}
