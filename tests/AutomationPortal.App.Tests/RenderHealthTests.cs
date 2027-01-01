using System.IO;
using AutomationPortal.App.Infrastructure;
using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.App.Tests;

public sealed class RenderHealthTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "automationportal-tests", "rh-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void Hidden_desktop_skips_check_without_retrying_or_falling_back(bool isBlank, bool alreadyRetried)
    {
        var action = RenderHealthPolicy.Evaluate(desktopShown: false, isBlank, alreadyRetried, fallbackAllowed: true);
        Assert.Equal(RenderHealthAction.SkipDesktopHidden, action);
    }

    [Fact]
    public void First_blank_hit_on_shown_desktop_retries_once_before_fallback()
    {
        var first = RenderHealthPolicy.Evaluate(desktopShown: true, isBlank: true, alreadyRetried: false, fallbackAllowed: true);
        var second = RenderHealthPolicy.Evaluate(desktopShown: true, isBlank: true, alreadyRetried: true, fallbackAllowed: true);
        Assert.Equal(RenderHealthAction.RetryOnce, first);
        Assert.Equal(RenderHealthAction.FallbackToSoftware, second);
    }

    [Fact]
    public void Painted_window_reports_ok_and_software_blank_does_not_fallback_again()
    {
        Assert.Equal(RenderHealthAction.PaintedOk, RenderHealthPolicy.Evaluate(true, false, false, true));
        Assert.Equal(RenderHealthAction.StillBlankInSoftware, RenderHealthPolicy.Evaluate(true, true, false, false));
    }

    [Fact]
    public void Single_confirmed_blank_hit_does_not_write_permanent_marker()
    {
        var paths = AutomationPortalPaths.ForRoot(_root);
        var promoted = RenderHealthPolicy.RecordConfirmedBlankHit(paths);
        Assert.False(promoted);
        Assert.False(RenderHealthPolicy.HasPermanentMarker(paths));
        Assert.True(File.Exists(RenderHealthPolicy.StateFile(paths)));
    }

    [Fact]
    public void Healthy_hardware_paint_clears_prior_strike()
    {
        var paths = AutomationPortalPaths.ForRoot(_root);
        Assert.False(RenderHealthPolicy.RecordConfirmedBlankHit(paths));
        RenderHealthPolicy.RecordHealthyHardwarePaint(paths);

        // A later isolated blank hit starts fresh and still does not write the permanent marker.
        Assert.False(RenderHealthPolicy.RecordConfirmedBlankHit(paths));
        Assert.False(RenderHealthPolicy.HasPermanentMarker(paths));
    }

    [Fact]
    public void Consecutive_confirmed_blank_hits_promote_to_permanent_marker()
    {
        var paths = AutomationPortalPaths.ForRoot(_root);
        Assert.False(RenderHealthPolicy.RecordConfirmedBlankHit(paths));
        Assert.True(RenderHealthPolicy.RecordConfirmedBlankHit(paths));
        Assert.True(RenderHealthPolicy.HasPermanentMarker(paths));
    }
}
