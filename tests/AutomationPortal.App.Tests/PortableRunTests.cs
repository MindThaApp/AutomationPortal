using System.IO;
using AutomationPortal.App;
using AutomationPortal.App.Logic;
using AutomationPortal.App.Services;
using AutomationPortal.App.Startup;
using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.App.Tests;

/// <summary>A portable run (marker beside the exe) is a real session: none of the test/developer gates open for it.</summary>
public sealed class PortableRunTests : IDisposable
{
    private readonly string _exeDir = Path.Combine(Path.GetTempPath(), "automationportal-portable-app-tests", Guid.NewGuid().ToString("N")[..8]);

    public PortableRunTests() => Directory.CreateDirectory(_exeDir);

    public void Dispose() { try { Directory.Delete(_exeDir, true); } catch { } }

    private DataLocation Portable()
    {
        File.WriteAllBytes(Path.Combine(_exeDir, PortableMode.MarkerFileName), Array.Empty<byte>());
        return PortableMode.Resolve(null, _exeDir, isPackaged: false);
    }

    [Fact]
    public void Portable_is_not_a_custom_data_root_so_Welcome_is_not_suppressed()
    {
        var location = Portable();
        Assert.True(location.IsPortable);
        Assert.True(FirstRun.ShouldShowWelcome(new AppSettings(), background: false, customDataRoot: location.IsCustomDataRoot, showRequested: false, shortcutCount: 0));
    }

    [Fact]
    public void Portable_keeps_Whats_new_and_the_developer_gates_closed_or_normal()
    {
        var location = Portable();
        // An upgrade shows What's new as in a normal run.
        var plan = WhatsNew.Plan("1.0.0", new Version(1, 0, 10), welcomeShownBefore: true, welcomeShowingNow: false, background: false, customDataRoot: location.IsCustomDataRoot, hasContent: _ => true);
        Assert.True(plan.Show);
        // The drop route and the simulated plan stay off without --data-root.
        Assert.False(AutomationRoute.IsEnabled(location.IsCustomDataRoot, "panel"));
        Assert.Null(SimulatedPlan.TryCreate("pro", location.IsCustomDataRoot, _exeDir));
        // Only an explicit root opens them.
        Assert.True(AutomationRoute.IsEnabled(customDataRoot: true, "panel"));
        Assert.False(AutomationRoute.IsEnabled(customDataRoot: true, null));
    }

    [Fact]
    public void Portable_crash_reporting_is_not_blocked_but_a_throwaway_root_is()
    {
        Assert.False(CrashReporting.IsBlocked(explicitDataRoot: null, sandbox: false, noReportsVariable: null));
        Assert.True(CrashReporting.IsBlocked("C:\\throwaway", false, null));
        Assert.True(CrashReporting.IsBlocked(null, true, null));
        Assert.True(CrashReporting.IsBlocked(null, false, "1"));
    }

    [Fact]
    public void Portable_alone_never_opens_the_automation_route_whatever_else_is_given()
    {
        // Marker present, no --data-root: not a custom root, so the one route gate stays closed with or without --show.
        var location = Portable();
        Assert.True(location.IsPortable);
        Assert.False(location.IsCustomDataRoot);
        Assert.False(AutomationRoute.IsEnabled(location.IsCustomDataRoot, null));
        Assert.False(AutomationRoute.IsEnabled(location.IsCustomDataRoot, "panel"));
        Assert.Null(SimulatedPlan.TryCreate("pro", location.IsCustomDataRoot, _exeDir));
    }

    [Fact]
    public void Marker_with_data_root_and_show_is_explicit_root_developer_mode()
    {
        File.WriteAllBytes(Path.Combine(_exeDir, PortableMode.MarkerFileName), Array.Empty<byte>());
        var location = PortableMode.Resolve("C:\\throwaway", _exeDir, isPackaged: false);
        // The explicit root wins: it is the developer/test mode, not the portable layout.
        Assert.True(location.IsCustomDataRoot);
        Assert.False(location.IsPortable);
        Assert.True(AutomationRoute.IsEnabled(location.IsCustomDataRoot, "panel"));
        Assert.False(AutomationRoute.IsEnabled(location.IsCustomDataRoot, null));
    }}
