using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.Core.Tests;

public sealed class PrerequisiteStateTests
{
    [Fact]
    public void Every_status_produces_one_non_empty_status_line_and_consistent_action_flags()
    {
        foreach (var status in Enum.GetValues<PrerequisiteStatus>())
        {
            var eval = PrerequisiteState.Evaluate(status);

            Assert.Equal(status, eval.Status);
            Assert.False(string.IsNullOrWhiteSpace(eval.StatusLine));
            Assert.Equal(eval.Action != PrerequisiteAction.None, eval.IsActionAvailable);
            if (eval.IsActionAvailable)
                Assert.False(string.IsNullOrWhiteSpace(eval.ActionLabel));
            else
                Assert.Null(eval.ActionLabel);
        }
    }

    [Fact]
    public void Unavailable_and_unknown_status_produce_not_available_with_optional_retry()
    {
        var noRetry = PrerequisiteState.Evaluate(PrerequisiteStatus.Unavailable, detail: "Driver missing.");
        Assert.Equal("Not available. Driver missing.", noRetry.StatusLine);
        Assert.Equal(PrerequisiteAction.None, noRetry.Action);
        Assert.Null(noRetry.ActionLabel);

        var withRetry = PrerequisiteState.Evaluate((PrerequisiteStatus)999, canRetry: true);
        Assert.Equal("Not available", withRetry.StatusLine);
        Assert.Equal(PrerequisiteAction.Retry, withRetry.Action);
        Assert.Equal("Check again", withRetry.ActionLabel);
    }

    [Fact]
    public void Not_answering_prefers_retry_then_open()
    {
        var retry = PrerequisiteState.Evaluate(PrerequisiteStatus.NotAnswering, detail: "Timed out.", canRetry: true, canOpen: true);
        Assert.Equal("Didn't answer. Timed out.", retry.StatusLine);
        Assert.Equal(PrerequisiteAction.Retry, retry.Action);
        Assert.Equal("Check again", retry.ActionLabel);

        var open = PrerequisiteState.Evaluate(PrerequisiteStatus.NotAnswering, canOpen: true);
        Assert.Equal(PrerequisiteAction.Open, open.Action);
        Assert.Equal("Open", open.ActionLabel);
    }

    [Fact]
    public void BuildStatusLine_handles_blank_and_punctuated_details()
    {
        Assert.Equal("Ready", PrerequisiteState.BuildStatusLine(PrerequisiteStatus.Ready, "Ready.", "   ", null));
        Assert.Equal("Ready. Connected.", PrerequisiteState.BuildStatusLine(PrerequisiteStatus.Ready, "Ready", "Connected.", null));
        Assert.Equal("Control off. Enable link", PrerequisiteState.BuildStatusLine(PrerequisiteStatus.ControlOff, "Control off", "Ignored detail.", "Enable link"));
    }

    [Fact]
    public void Ready_offers_open_only_when_supported()
    {
        var withoutOpen = PrerequisiteState.Evaluate(PrerequisiteStatus.Ready, detail: "Connected to the helper app.");
        Assert.Equal("Ready. Connected to the helper app.", withoutOpen.StatusLine);
        Assert.Equal(PrerequisiteAction.None, withoutOpen.Action);
        Assert.False(withoutOpen.IsActionAvailable);
        Assert.Null(withoutOpen.ActionLabel);

        var withOpen = PrerequisiteState.Evaluate(PrerequisiteStatus.Ready, detail: "Connected to the helper app.", canOpen: true);
        Assert.Equal("Ready. Connected to the helper app.", withOpen.StatusLine);
        Assert.Equal(PrerequisiteAction.Open, withOpen.Action);
        Assert.True(withOpen.IsActionAvailable);
        Assert.Equal("Open", withOpen.ActionLabel);
    }

    [Fact]
    public void Checking_and_coming_soon_offer_no_action_even_when_flags_are_set()
    {
        var checking = PrerequisiteState.Evaluate(
            PrerequisiteStatus.Checking,
            detail: "Looking for the companion app.",
            canInstall: true, canStart: true, canOpen: true, canOpenSettings: true, canAllow: true, canRetry: true);
        Assert.Equal("Checking. Looking for the companion app.", checking.StatusLine);
        Assert.Equal(PrerequisiteAction.None, checking.Action);
        Assert.False(checking.IsActionAvailable);

        var soon = PrerequisiteState.Evaluate(
            PrerequisiteStatus.ComingSoon,
            detail: "Planned for a future release.",
            canInstall: true, canStart: true, canOpen: true, canOpenSettings: true, canAllow: true, canRetry: true);
        Assert.Equal("Coming soon. Planned for a future release.", soon.StatusLine);
        Assert.Equal(PrerequisiteAction.None, soon.Action);
        Assert.False(soon.IsActionAvailable);
    }

    [Fact]
    public void Not_installed_offers_install_only_when_installable()
    {
        var noStore = PrerequisiteState.Evaluate(PrerequisiteStatus.NotInstalled, detail: "Add it to use this feature.");
        Assert.Equal("Not installed. Add it to use this feature.", noStore.StatusLine);
        Assert.Equal(PrerequisiteAction.None, noStore.Action);
        Assert.Null(noStore.ActionLabel);

        var withStore = PrerequisiteState.Evaluate(PrerequisiteStatus.NotInstalled, detail: "Add it to use this feature.", canInstall: true);
        Assert.Equal(PrerequisiteAction.Install, withStore.Action);
        Assert.Equal("Get it", withStore.ActionLabel);
        Assert.True(withStore.IsActionAvailable);
    }

    [Fact]
    public void Not_running_prefers_start_then_open()
    {
        var startable = PrerequisiteState.Evaluate(PrerequisiteStatus.NotRunning, detail: "Start the helper app to continue.", canStart: true, canOpen: true);
        Assert.Equal("Not running. Start the helper app to continue.", startable.StatusLine);
        Assert.Equal(PrerequisiteAction.Start, startable.Action);
        Assert.Equal("Start", startable.ActionLabel);

        var openOnly = PrerequisiteState.Evaluate(PrerequisiteStatus.NotRunning, detail: "Start the helper app to continue.", canOpen: true);
        Assert.Equal(PrerequisiteAction.Open, openOnly.Action);
        Assert.Equal("Open", openOnly.ActionLabel);

        var neither = PrerequisiteState.Evaluate(PrerequisiteStatus.NotRunning, detail: "Start the helper app to continue.");
        Assert.Equal(PrerequisiteAction.None, neither.Action);
    }

    [Fact]
    public void Control_off_prioritizes_fix_detail_and_offers_open_settings_or_open()
    {
        var eval = PrerequisiteState.Evaluate(
            PrerequisiteStatus.ControlOff,
            detail: "Companion app description.",
            fixDetail: "Turn on external links in the companion app.",
            canOpenSettings: true,
            canOpen: true);
        Assert.Equal("Control off. Turn on external links in the companion app.", eval.StatusLine);
        Assert.Equal(PrerequisiteAction.OpenSettings, eval.Action);
        Assert.Equal("Open settings", eval.ActionLabel);

        var openFallback = PrerequisiteState.Evaluate(
            PrerequisiteStatus.ControlOff,
            detail: "Companion app description.",
            fixDetail: "Turn on external links in the companion app.",
            canOpen: true);
        Assert.Equal(PrerequisiteAction.Open, openFallback.Action);
        Assert.Equal("Open", openFallback.ActionLabel);

        var noAction = PrerequisiteState.Evaluate(PrerequisiteStatus.ControlOff, detail: "Fallback description.");
        Assert.Equal("Control off. Fallback description.", noAction.StatusLine);
        Assert.Equal(PrerequisiteAction.None, noAction.Action);
    }

    [Fact]
    public void Permission_needed_prioritizes_fix_detail_and_offers_allow_then_open_settings()
    {
        var allow = PrerequisiteState.Evaluate(
            PrerequisiteStatus.PermissionNeeded,
            detail: "Background detail.",
            fixDetail: "Grant access so the shortcut can run.",
            canAllow: true,
            canOpenSettings: true);
        Assert.Equal("Permission needed. Grant access so the shortcut can run.", allow.StatusLine);
        Assert.Equal(PrerequisiteAction.Allow, allow.Action);
        Assert.Equal("Allow", allow.ActionLabel);

        var settingsFallback = PrerequisiteState.Evaluate(
            PrerequisiteStatus.PermissionNeeded,
            detail: "Background detail.",
            fixDetail: "Grant access in system settings.",
            canOpenSettings: true);
        Assert.Equal(PrerequisiteAction.OpenSettings, settingsFallback.Action);
        Assert.Equal("Open settings", settingsFallback.ActionLabel);
    }

    [Fact]
    public void Not_answering_offers_retry_then_open()
    {
        var retry = PrerequisiteState.Evaluate(PrerequisiteStatus.NotAnswering, detail: "No reply arrived in time.", canRetry: true, canOpen: true);
        Assert.Equal("Didn't answer. No reply arrived in time.", retry.StatusLine);
        Assert.Equal(PrerequisiteAction.Retry, retry.Action);
        Assert.Equal("Check again", retry.ActionLabel);

        var openFallback = PrerequisiteState.Evaluate(PrerequisiteStatus.NotAnswering, detail: "No reply arrived in time.", canOpen: true);
        Assert.Equal(PrerequisiteAction.Open, openFallback.Action);
        Assert.Equal("Open", openFallback.ActionLabel);
    }

    [Fact]
    public void Unavailable_offers_retry_only_when_requested()
    {
        var blocked = PrerequisiteState.Evaluate(PrerequisiteStatus.Unavailable, detail: "This feature is not supported on this device.");
        Assert.Equal("Not available. This feature is not supported on this device.", blocked.StatusLine);
        Assert.Equal(PrerequisiteAction.None, blocked.Action);
        Assert.False(blocked.IsActionAvailable);

        var retryable = PrerequisiteState.Evaluate(PrerequisiteStatus.Unavailable, detail: "Could not check right now.", canRetry: true);
        Assert.Equal(PrerequisiteAction.Retry, retryable.Action);
        Assert.Equal("Check again", retryable.ActionLabel);
    }

    [Fact]
    public void Build_status_line_trims_whitespace_and_trailing_period_on_headline()
    {
        Assert.Equal("Not installed. Browse files.", PrerequisiteState.BuildStatusLine(PrerequisiteStatus.NotInstalled, "  Not installed.  ", "  Browse files. ", null));
        Assert.Equal("Not available", PrerequisiteState.BuildStatusLine(PrerequisiteStatus.Unavailable, "   ", "  ", null));
        Assert.Equal("Control off. Turn on control.", PrerequisiteState.BuildStatusLine(PrerequisiteStatus.ControlOff, "Control off", "Blurb.", "  Turn on control. "));
    }
}
