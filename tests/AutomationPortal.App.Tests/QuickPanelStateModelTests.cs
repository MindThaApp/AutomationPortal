using AutomationPortal.App.Logic;
using Xunit;

namespace AutomationPortal.App.Tests;

public sealed class QuickPanelStateModelTests
{
    [Fact]
    public void LibraryEmpty_DisablesQuickRunAndPromptsRecord()
    {
        var model = QuickPanelStateModel.Evaluate(new QuickPanelInput(
            TotalLibraryCount: 0,
            PinnedCount: 0,
            ShownCount: 0,
            RunningCount: 0,
            AutomationsPaused: false,
            HasAutomations: false));

        Assert.Equal(QuickPanelState.LibraryEmpty, model.State);
        Assert.Equal(QuickPanelPrimaryAction.Record, model.PrimaryAction);
        Assert.False(model.IsCautionStatus);
        Assert.False(model.ShowTileList);
        Assert.True(model.ShowEmptyState);
        Assert.False(model.CanQuickRun);
        Assert.False(string.IsNullOrWhiteSpace(model.QuickRunTooltip));
        Assert.False(model.CanPauseAutomations);
        Assert.False(string.IsNullOrWhiteSpace(model.PauseButtonTooltip));
        Assert.False(model.PauseButtonShowsResume);
        Assert.False(string.IsNullOrWhiteSpace(model.StatusLine));
    }

    [Fact]
    public void NoPinnedShortcuts_EnablesQuickRunAndPromptsOpenLibrary()
    {
        var model = QuickPanelStateModel.Evaluate(new QuickPanelInput(
            TotalLibraryCount: 5,
            PinnedCount: 0,
            ShownCount: 0,
            RunningCount: 0,
            AutomationsPaused: false,
            HasAutomations: true));

        Assert.Equal(QuickPanelState.NoPinnedShortcuts, model.State);
        Assert.Equal(QuickPanelPrimaryAction.OpenLibrary, model.PrimaryAction);
        Assert.False(model.IsCautionStatus);
        Assert.False(model.ShowTileList);
        Assert.True(model.ShowEmptyState);
        Assert.True(model.CanQuickRun);
        Assert.True(model.CanPauseAutomations);
        Assert.False(model.PauseButtonShowsResume);
    }

    [Fact]
    public void AutomationsPaused_ShowsCautionStatusAndPromptsResume()
    {
        var model = QuickPanelStateModel.Evaluate(new QuickPanelInput(
            TotalLibraryCount: 6,
            PinnedCount: 3,
            ShownCount: 3,
            RunningCount: 0,
            AutomationsPaused: true,
            HasAutomations: false));

        Assert.Equal(QuickPanelState.AutomationsPaused, model.State);
        Assert.Equal(QuickPanelPrimaryAction.ResumeAutomations, model.PrimaryAction);
        Assert.True(model.IsCautionStatus);
        Assert.True(model.ShowTileList);
        Assert.False(model.ShowEmptyState);
        Assert.True(model.CanQuickRun);
        Assert.True(model.CanPauseAutomations);
        Assert.True(model.PauseButtonShowsResume);
    }

    [Fact]
    public void Running_SingleAndMultiple_ReportsRunningCount()
    {
        var one = QuickPanelStateModel.Evaluate(new QuickPanelInput(
            TotalLibraryCount: 6,
            PinnedCount: 3,
            ShownCount: 3,
            RunningCount: 1,
            AutomationsPaused: false,
            HasAutomations: true));

        var many = QuickPanelStateModel.Evaluate(new QuickPanelInput(
            TotalLibraryCount: 6,
            PinnedCount: 3,
            ShownCount: 3,
            RunningCount: 3,
            AutomationsPaused: false,
            HasAutomations: true));

        Assert.Equal(QuickPanelState.Running, one.State);
        Assert.Equal(QuickPanelState.Running, many.State);
        Assert.Equal(QuickPanelPrimaryAction.QuickRun, one.PrimaryAction);
        Assert.True(one.ShowTileList);
        Assert.False(one.ShowEmptyState);
        Assert.NotEqual(one.StatusLine, many.StatusLine);
        Assert.Contains("3", many.StatusLine);
    }

    [Fact]
    public void PinnedOverflow_ReportsShownAndTotalAndPromptsOpenLibrary()
    {
        var model = QuickPanelStateModel.Evaluate(new QuickPanelInput(
            TotalLibraryCount: 40,
            PinnedCount: 30,
            ShownCount: 24,
            RunningCount: 0,
            AutomationsPaused: false,
            HasAutomations: true));

        Assert.Equal(QuickPanelState.PinnedOverflow, model.State);
        Assert.Equal(QuickPanelPrimaryAction.OpenLibrary, model.PrimaryAction);
        Assert.True(model.ShowTileList);
        Assert.False(model.ShowEmptyState);
        Assert.Contains("24", model.StatusLine);
        Assert.Contains("30", model.StatusLine);
    }

    [Fact]
    public void Ready_SingleAndMultiple_ReportsReadyCount()
    {
        var one = QuickPanelStateModel.Evaluate(new QuickPanelInput(
            TotalLibraryCount: 4,
            PinnedCount: 1,
            ShownCount: 1,
            RunningCount: 0,
            AutomationsPaused: false,
            HasAutomations: false));

        var many = QuickPanelStateModel.Evaluate(new QuickPanelInput(
            TotalLibraryCount: 10,
            PinnedCount: 6,
            ShownCount: 6,
            RunningCount: 0,
            AutomationsPaused: false,
            HasAutomations: true));

        Assert.Equal(QuickPanelState.Ready, one.State);
        Assert.Equal(QuickPanelState.Ready, many.State);
        Assert.Equal(QuickPanelPrimaryAction.QuickRun, one.PrimaryAction);
        Assert.False(one.CanPauseAutomations);
        Assert.True(many.CanPauseAutomations);
        Assert.NotEqual(one.StatusLine, many.StatusLine);
        Assert.Contains("6", many.StatusLine);
    }

    [Fact]
    public void AllStates_ProduceDistinctStatusLines()
    {
        var lines = new[]
        {
            QuickPanelStateModel.Evaluate(new QuickPanelInput(0, 0, 0, 0, false, false)).StatusLine,
            QuickPanelStateModel.Evaluate(new QuickPanelInput(5, 0, 0, 0, false, true)).StatusLine,
            QuickPanelStateModel.Evaluate(new QuickPanelInput(5, 3, 3, 0, true, true)).StatusLine,
            QuickPanelStateModel.Evaluate(new QuickPanelInput(5, 3, 3, 2, false, true)).StatusLine,
            QuickPanelStateModel.Evaluate(new QuickPanelInput(30, 28, 24, 0, false, true)).StatusLine,
            QuickPanelStateModel.Evaluate(new QuickPanelInput(5, 3, 3, 0, false, true)).StatusLine,
        };

        Assert.Equal(lines.Length, lines.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void NegativeInputs_AreClampedSafely()
    {
        var model = QuickPanelStateModel.Evaluate(new QuickPanelInput(
            TotalLibraryCount: -3,
            PinnedCount: -1,
            ShownCount: -5,
            RunningCount: -2,
            AutomationsPaused: false,
            HasAutomations: false));

        Assert.Equal(QuickPanelState.LibraryEmpty, model.State);
        Assert.False(model.CanQuickRun);
    }
}
