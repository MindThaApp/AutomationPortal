using AutomationPortal.App.Logic;
using Xunit;

namespace AutomationPortal.App.Tests;

public sealed class AutomationsPageStateModelTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 14, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Empty_HidesPauseToggle_AndShowsEmptyStateAsPrimary()
    {
        var model = AutomationsPageStateModel.Evaluate(new AutomationsPageInput(
            TotalCount: 0,
            EnabledCount: 0,
            ProblemCount: 0,
            AutomationsPaused: false,
            AutomationsPausedUntil: null,
            Now: Now));

        Assert.Equal(AutomationsPageState.Empty, model.State);
        Assert.Equal(AutomationsPrimaryAction.CreateFirst, model.PrimaryAction);
        Assert.True(model.ShowEmptyState);
        Assert.False(model.ShowList);
        Assert.False(model.ShowStatusBanner);
        Assert.Equal(AutomationsBannerSeverity.None, model.BannerSeverity);
        Assert.False(model.ShowPauseToggle);
        Assert.False(model.PauseToggleEnabled);
        Assert.False(model.NewAutomationIsPrimary);
        Assert.False(string.IsNullOrWhiteSpace(model.StatusLine));
        Assert.False(string.IsNullOrWhiteSpace(model.PauseToggleTooltip));
    }

    [Fact]
    public void PausedIndefinitely_ShowsCautionBannerWithResumeAllPrimary()
    {
        var model = AutomationsPageStateModel.Evaluate(new AutomationsPageInput(
            TotalCount: 3,
            EnabledCount: 2,
            ProblemCount: 0,
            AutomationsPaused: true,
            AutomationsPausedUntil: null,
            Now: Now));

        Assert.Equal(AutomationsPageState.PausedIndefinitely, model.State);
        Assert.Equal(AutomationsPrimaryAction.ResumeAll, model.PrimaryAction);
        Assert.True(model.ShowStatusBanner);
        Assert.Equal(AutomationsBannerSeverity.Caution, model.BannerSeverity);
        Assert.True(model.ShowPauseToggle);
        Assert.True(model.PauseToggleEnabled);
        Assert.True(model.PauseToggleChecked);
        Assert.False(model.ShowEmptyState);
        Assert.True(model.ShowList);
        Assert.False(model.NewAutomationIsPrimary);
        Assert.Contains("paused", model.StatusLine, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PausedUntil_IncludesUntilTimeInStatusLine()
    {
        var until = Now.AddHours(1);
        var model = AutomationsPageStateModel.Evaluate(new AutomationsPageInput(
            TotalCount: 2,
            EnabledCount: 2,
            ProblemCount: 0,
            AutomationsPaused: true,
            AutomationsPausedUntil: until,
            Now: Now));

        Assert.Equal(AutomationsPageState.PausedUntil, model.State);
        Assert.Equal(AutomationsPrimaryAction.ResumeAll, model.PrimaryAction);
        Assert.True(model.ShowStatusBanner);
        Assert.Equal(AutomationsBannerSeverity.Caution, model.BannerSeverity);
        Assert.True(model.PauseToggleChecked);
        Assert.Contains(TrayMenuLogic.DescribeUntil(until, Now), model.StatusLine);
    }

    [Fact]
    public void ExpiredPause_FallsThroughToActive()
    {
        var model = AutomationsPageStateModel.Evaluate(new AutomationsPageInput(
            TotalCount: 2,
            EnabledCount: 2,
            ProblemCount: 0,
            AutomationsPaused: true,
            AutomationsPausedUntil: Now.AddMinutes(-5),
            Now: Now));

        Assert.Equal(AutomationsPageState.Active, model.State);
        Assert.False(model.PauseToggleChecked);
        Assert.False(model.ShowStatusBanner);
        Assert.True(model.NewAutomationIsPrimary);
    }

    [Fact]
    public void AllDisabled_DisablesPauseToggleWithReason_AndOffersTurnAllOn()
    {
        var model = AutomationsPageStateModel.Evaluate(new AutomationsPageInput(
            TotalCount: 3,
            EnabledCount: 0,
            ProblemCount: 0,
            AutomationsPaused: false,
            AutomationsPausedUntil: null,
            Now: Now));

        Assert.Equal(AutomationsPageState.AllDisabled, model.State);
        Assert.Equal(AutomationsPrimaryAction.EnableAll, model.PrimaryAction);
        Assert.True(model.ShowStatusBanner);
        Assert.Equal(AutomationsBannerSeverity.Info, model.BannerSeverity);
        Assert.True(model.ShowPauseToggle);
        Assert.False(model.PauseToggleEnabled);
        Assert.False(model.PauseToggleChecked);
        Assert.False(model.NewAutomationIsPrimary);
        Assert.Contains("at least one", model.PauseToggleTooltip, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void HasProblems_SingleAndMultiple_ShowsCriticalBannerAndFixAction()
    {
        var brokenId = Guid.NewGuid();
        var one = AutomationsPageStateModel.Evaluate(new AutomationsPageInput(
            TotalCount: 3,
            EnabledCount: 2,
            ProblemCount: 1,
            AutomationsPaused: false,
            AutomationsPausedUntil: null,
            Now: Now,
            FirstProblemAutomationId: brokenId));

        Assert.Equal(AutomationsPageState.HasProblems, one.State);
        Assert.Equal(AutomationsPrimaryAction.FixFirstProblem, one.PrimaryAction);
        Assert.Equal(brokenId, one.FirstProblemAutomationId);
        Assert.True(one.ShowStatusBanner);
        Assert.Equal(AutomationsBannerSeverity.Critical, one.BannerSeverity);
        Assert.True(one.PauseToggleEnabled);
        Assert.False(one.NewAutomationIsPrimary);
        Assert.Contains("1 automation", one.StatusLine, StringComparison.OrdinalIgnoreCase);

        var many = AutomationsPageStateModel.Evaluate(new AutomationsPageInput(
            TotalCount: 4,
            EnabledCount: 3,
            ProblemCount: 2,
            AutomationsPaused: false,
            AutomationsPausedUntil: null,
            Now: Now,
            FirstProblemAutomationId: brokenId));

        Assert.Equal(AutomationsPageState.HasProblems, many.State);
        Assert.Contains("2 automations", many.StatusLine, StringComparison.OrdinalIgnoreCase);
        Assert.NotEqual(one.StatusLine, many.StatusLine);
    }

    [Fact]
    public void Active_ReportsExactCounts_AndMakesNewAutomationPrimary()
    {
        var one = AutomationsPageStateModel.Evaluate(new AutomationsPageInput(1, 1, 0, false, null, Now));
        var all = AutomationsPageStateModel.Evaluate(new AutomationsPageInput(3, 3, 0, false, null, Now));
        var some = AutomationsPageStateModel.Evaluate(new AutomationsPageInput(4, 2, 0, false, null, Now));

        Assert.Equal(AutomationsPageState.Active, one.State);
        Assert.Equal(AutomationsPrimaryAction.CreateNew, one.PrimaryAction);
        Assert.False(one.ShowStatusBanner);
        Assert.True(one.ShowPauseToggle);
        Assert.True(one.PauseToggleEnabled);
        Assert.False(one.PauseToggleChecked);
        Assert.True(one.NewAutomationIsPrimary);
        Assert.Contains("1 automation", one.StatusLine, StringComparison.OrdinalIgnoreCase);

        Assert.Contains("3 automations", all.StatusLine, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("2 of 4", some.StatusLine, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void EveryState_HasDistinctStatusLine()
    {
        var lines = new[]
        {
            AutomationsPageStateModel.Evaluate(new AutomationsPageInput(0, 0, 0, false, null, Now)).StatusLine,
            AutomationsPageStateModel.Evaluate(new AutomationsPageInput(2, 2, 0, true, null, Now)).StatusLine,
            AutomationsPageStateModel.Evaluate(new AutomationsPageInput(2, 2, 0, true, Now.AddHours(1), Now)).StatusLine,
            AutomationsPageStateModel.Evaluate(new AutomationsPageInput(2, 0, 0, false, null, Now)).StatusLine,
            AutomationsPageStateModel.Evaluate(new AutomationsPageInput(2, 2, 1, false, null, Now)).StatusLine,
            AutomationsPageStateModel.Evaluate(new AutomationsPageInput(2, 2, 0, false, null, Now)).StatusLine,
        };

        Assert.Equal(lines.Length, lines.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void ClampsOutOfRangeCountsSafely()
    {
        var model = AutomationsPageStateModel.Evaluate(new AutomationsPageInput(
            TotalCount: -2,
            EnabledCount: 5,
            ProblemCount: 3,
            AutomationsPaused: false,
            AutomationsPausedUntil: null,
            Now: Now));

        Assert.Equal(AutomationsPageState.Empty, model.State);
    }
}
