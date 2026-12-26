using AutomationPortal.App.Logic;
using Xunit;

namespace AutomationPortal.App.Tests;

public class RunHistoryPageStateModelTests
{
    [Theory]
    [InlineData(0, "The file is in use.", false)]
    [InlineData(3, null, true)]
    public void A_history_that_cannot_be_read_is_not_called_empty(int damaged, string? problem, bool canClear)
    {
        var model = RunHistoryPageStateModel.Evaluate(new RunHistoryPageInput(0, 0, false, DamagedLines: damaged, FileProblem: problem));
        Assert.Equal(RunHistoryPageState.Unreadable, model.State);
        Assert.Equal(RunHistoryPrimaryAction.TryAgain, model.PrimaryAction);
        Assert.True(model.ShowTryAgainButton);
        Assert.False(model.ShowOpenShortcutsButton);
        Assert.True(model.ShowEmptyState);
        Assert.Equal(canClear, model.ClearHistoryEnabled);
        Assert.Contains("Couldn't read", model.EmptyTitle);
        Assert.Contains(problem ?? "nothing in it can be understood", model.EmptyBody);
    }

    [Fact]
    public void Runs_that_are_missing_from_the_list_are_mentioned()
    {
        var whole = RunHistoryPageStateModel.Evaluate(new RunHistoryPageInput(12, 12, false));
        var part = RunHistoryPageStateModel.Evaluate(new RunHistoryPageInput(12, 12, false, DamagedLines: 1));
        Assert.Equal(whole.State, part.State);
        Assert.Equal(whole.StatusLine + " Some runs couldn't be read.", part.StatusLine);
        Assert.False(part.ShowTryAgainButton);
        Assert.True(part.ClearHistoryEnabled);

        var locked = RunHistoryPageStateModel.Evaluate(new RunHistoryPageInput(12, 12, false, FileProblem: "in use"));
        Assert.False(locked.ClearHistoryEnabled);
        Assert.Contains("in use", locked.ClearHistoryTooltip);
    }

    [Fact]
    public void No_runs_yet_disables_filters_and_clear_with_reason_tooltips_and_promotes_open_shortcuts()
    {
        var model = RunHistoryPageStateModel.Evaluate(new RunHistoryPageInput(
            TotalCount: 0,
            VisibleCount: 0,
            HasActiveFilters: false));

        Assert.Equal(RunHistoryPageState.NoRunsYet, model.State);
        Assert.False(string.IsNullOrWhiteSpace(model.StatusLine));
        Assert.Equal(RunHistoryPrimaryAction.OpenShortcuts, model.PrimaryAction);
        Assert.False(string.IsNullOrWhiteSpace(model.PrimaryActionLabel));
        Assert.False(string.IsNullOrWhiteSpace(model.PrimaryActionTooltip));
        Assert.False(model.ShowContentGrid);
        Assert.True(model.ShowEmptyState);
        Assert.False(model.ShowClearFiltersButton);
        Assert.True(model.ShowOpenShortcutsButton);
        Assert.True(model.OpenShortcutsIsPrimary);
        Assert.False(model.FiltersEnabled);
        Assert.False(string.IsNullOrWhiteSpace(model.FiltersTooltip));
        Assert.False(model.ClearHistoryEnabled);
        Assert.False(string.IsNullOrWhiteSpace(model.ClearHistoryTooltip));
        Assert.False(string.IsNullOrWhiteSpace(model.EmptyTitle));
        Assert.False(string.IsNullOrWhiteSpace(model.EmptyBody));
    }

    [Fact]
    public void Filtered_empty_keeps_filters_and_clear_enabled_and_promotes_clear_filters()
    {
        var model = RunHistoryPageStateModel.Evaluate(new RunHistoryPageInput(
            TotalCount: 12,
            VisibleCount: 0,
            HasActiveFilters: true));

        Assert.Equal(RunHistoryPageState.FilteredEmpty, model.State);
        Assert.Contains("12", model.StatusLine);
        Assert.Equal(RunHistoryPrimaryAction.ClearFilters, model.PrimaryAction);
        Assert.False(string.IsNullOrWhiteSpace(model.PrimaryActionLabel));
        Assert.False(string.IsNullOrWhiteSpace(model.PrimaryActionTooltip));
        Assert.False(model.ShowContentGrid);
        Assert.True(model.ShowEmptyState);
        Assert.True(model.ShowClearFiltersButton);
        Assert.False(model.ShowOpenShortcutsButton);
        Assert.False(model.OpenShortcutsIsPrimary);
        Assert.True(model.FiltersEnabled);
        Assert.Null(model.FiltersTooltip);
        Assert.True(model.ClearHistoryEnabled);
        Assert.False(string.IsNullOrWhiteSpace(model.ClearHistoryTooltip));
    }

    [Fact]
    public void Showing_filtered_reports_visible_and_total_counts_and_enables_all_controls()
    {
        var model = RunHistoryPageStateModel.Evaluate(new RunHistoryPageInput(
            TotalCount: 25,
            VisibleCount: 4,
            HasActiveFilters: true));

        Assert.Equal(RunHistoryPageState.ShowingFiltered, model.State);
        Assert.Contains("4", model.StatusLine);
        Assert.Contains("25", model.StatusLine);
        Assert.Equal(RunHistoryPrimaryAction.None, model.PrimaryAction);
        Assert.True(model.ShowContentGrid);
        Assert.False(model.ShowEmptyState);
        Assert.False(model.ShowClearFiltersButton);
        Assert.False(model.ShowOpenShortcutsButton);
        Assert.True(model.FiltersEnabled);
        Assert.Null(model.FiltersTooltip);
        Assert.True(model.ClearHistoryEnabled);
    }

    [Fact]
    public void Showing_all_uses_summary_override_when_provided_and_singular_or_plural_otherwise()
    {
        var one = RunHistoryPageStateModel.Evaluate(new RunHistoryPageInput(
            TotalCount: 1,
            VisibleCount: 1,
            HasActiveFilters: false));
        Assert.Equal(RunHistoryPageState.ShowingAll, one.State);
        Assert.Contains("1", one.StatusLine);
        Assert.True(one.ShowContentGrid);
        Assert.True(one.FiltersEnabled);
        Assert.True(one.ClearHistoryEnabled);

        var many = RunHistoryPageStateModel.Evaluate(new RunHistoryPageInput(
            TotalCount: 9,
            VisibleCount: 9,
            HasActiveFilters: false));
        Assert.Equal(RunHistoryPageState.ShowingAll, many.State);
        Assert.Contains("9", many.StatusLine);

        var overridden = RunHistoryPageStateModel.Evaluate(new RunHistoryPageInput(
            TotalCount: 9,
            VisibleCount: 9,
            HasActiveFilters: false,
            SummaryOverride: "9 runs in the last 7 days"));
        Assert.Equal(RunHistoryPageState.ShowingAll, overridden.State);
        Assert.Equal("9 runs in the last 7 days", overridden.StatusLine);
    }

    [Fact]
    public void Every_state_has_a_distinct_honest_status_line()
    {
        var noRuns = RunHistoryPageStateModel.Evaluate(new RunHistoryPageInput(0, 0, false)).StatusLine;
        var filteredEmpty = RunHistoryPageStateModel.Evaluate(new RunHistoryPageInput(5, 0, true)).StatusLine;
        var showingFiltered = RunHistoryPageStateModel.Evaluate(new RunHistoryPageInput(5, 2, true)).StatusLine;
        var showingAll = RunHistoryPageStateModel.Evaluate(new RunHistoryPageInput(5, 5, false)).StatusLine;

        var lines = new[] { noRuns, filteredEmpty, showingFiltered, showingAll };
        Assert.Equal(lines.Length, lines.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void Negative_and_out_of_range_counts_are_clamped_safely()
    {
        var negativeTotal = RunHistoryPageStateModel.Evaluate(new RunHistoryPageInput(-3, -1, true));
        Assert.Equal(RunHistoryPageState.NoRunsYet, negativeTotal.State);
        Assert.False(negativeTotal.FiltersEnabled);

        var visibleExceedsTotal = RunHistoryPageStateModel.Evaluate(new RunHistoryPageInput(3, 10, true));
        Assert.Equal(RunHistoryPageState.ShowingFiltered, visibleExceedsTotal.State);
        Assert.Contains("3", visibleExceedsTotal.StatusLine);
    }
}
