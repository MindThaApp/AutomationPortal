using AutomationPortal.App.Logic;
using Xunit;

namespace AutomationPortal.App.Tests;

public class SnippetsPageStateModelTests
{
    [Fact]
    public void Empty_state_shows_empty_panel_hides_main_grid_and_disables_editor_with_reason()
    {
        var model = SnippetsPageStateModel.Evaluate(new SnippetsPageInput(
            TotalCount: 0,
            EnabledCount: 0,
            VisibleCount: 0,
            HasFolders: false,
            HasSelection: false));

        Assert.Equal(SnippetsPageState.Empty, model.State);
        Assert.Equal(SnippetsPrimaryAction.AddStarters, model.PrimaryAction);
        Assert.False(model.ShowStatusBanner);
        Assert.Equal(SnippetsBannerSeverity.None, model.BannerSeverity);
        Assert.True(model.ShowEmptyState);
        Assert.False(model.ShowFilteredEmptyState);
        Assert.False(model.ShowMainGrid);
        Assert.False(model.ShowList);
        Assert.False(model.ShowFolderFilter);
        Assert.False(model.EditorEnabled);
        Assert.False(string.IsNullOrWhiteSpace(model.EditorTooltip));
        Assert.False(model.DeleteEnabled);
        Assert.False(string.IsNullOrWhiteSpace(model.DeleteTooltip));
        Assert.False(model.NewSnippetIsPrimary);
        Assert.False(string.IsNullOrWhiteSpace(model.StatusLine));
    }

    [Fact]
    public void FilteredEmpty_state_shows_filtered_empty_with_clear_filter_primary_action()
    {
        var model = SnippetsPageStateModel.Evaluate(new SnippetsPageInput(
            TotalCount: 5,
            EnabledCount: 3,
            VisibleCount: 0,
            HasFolders: true,
            HasSelection: false));

        Assert.Equal(SnippetsPageState.FilteredEmpty, model.State);
        Assert.Equal(SnippetsPrimaryAction.ClearFilter, model.PrimaryAction);
        Assert.Contains("5", model.StatusLine);
        Assert.False(model.ShowStatusBanner);
        Assert.False(model.ShowEmptyState);
        Assert.True(model.ShowFilteredEmptyState);
        Assert.True(model.ShowMainGrid);
        Assert.False(model.ShowList);
        Assert.True(model.ShowFolderFilter);
        Assert.False(model.EditorEnabled);
        Assert.False(string.IsNullOrWhiteSpace(model.EditorTooltip));
        Assert.False(model.DeleteEnabled);
        Assert.False(string.IsNullOrWhiteSpace(model.DeleteTooltip));
        Assert.False(model.NewSnippetIsPrimary);
        Assert.False(string.IsNullOrWhiteSpace(model.PrimaryActionTooltip));
    }

    [Fact]
    public void AllDisabled_state_shows_caution_banner_with_enable_all_primary_action()
    {
        var model = SnippetsPageStateModel.Evaluate(new SnippetsPageInput(
            TotalCount: 3,
            EnabledCount: 0,
            VisibleCount: 3,
            HasFolders: false,
            HasSelection: true));

        Assert.Equal(SnippetsPageState.AllDisabled, model.State);
        Assert.Equal(SnippetsPrimaryAction.EnableAll, model.PrimaryAction);
        Assert.True(model.ShowStatusBanner);
        Assert.Equal(SnippetsBannerSeverity.Caution, model.BannerSeverity);
        Assert.False(model.ShowEmptyState);
        Assert.False(model.ShowFilteredEmptyState);
        Assert.True(model.ShowMainGrid);
        Assert.True(model.ShowList);
        Assert.False(model.ShowFolderFilter);
        Assert.True(model.EditorEnabled);
        Assert.Null(model.EditorTooltip);
        Assert.True(model.DeleteEnabled);
        Assert.False(string.IsNullOrWhiteSpace(model.DeleteTooltip));
        Assert.False(model.NewSnippetIsPrimary);
        Assert.False(string.IsNullOrWhiteSpace(model.PrimaryActionLabel));
        Assert.False(string.IsNullOrWhiteSpace(model.PrimaryActionTooltip));
    }

    [Fact]
    public void Active_state_with_single_snippet_uses_singular_status_and_new_snippet_primary()
    {
        var model = SnippetsPageStateModel.Evaluate(new SnippetsPageInput(
            TotalCount: 1,
            EnabledCount: 1,
            VisibleCount: 1,
            HasFolders: false,
            HasSelection: true));

        Assert.Equal(SnippetsPageState.Active, model.State);
        Assert.Equal(SnippetsPrimaryAction.CreateNew, model.PrimaryAction);
        Assert.Contains("1", model.StatusLine);
        Assert.False(model.ShowStatusBanner);
        Assert.Equal(SnippetsBannerSeverity.None, model.BannerSeverity);
        Assert.True(model.ShowMainGrid);
        Assert.True(model.ShowList);
        Assert.True(model.EditorEnabled);
        Assert.Null(model.EditorTooltip);
        Assert.True(model.DeleteEnabled);
        Assert.True(model.NewSnippetIsPrimary);
    }

    [Fact]
    public void Active_state_with_all_enabled_reports_total_active_count()
    {
        var model = SnippetsPageStateModel.Evaluate(new SnippetsPageInput(
            TotalCount: 4,
            EnabledCount: 4,
            VisibleCount: 4,
            HasFolders: true,
            HasSelection: true));

        Assert.Equal(SnippetsPageState.Active, model.State);
        Assert.Contains("4", model.StatusLine);
        Assert.True(model.ShowFolderFilter);
        Assert.True(model.NewSnippetIsPrimary);
    }

    [Fact]
    public void Active_state_with_partial_enabled_reports_enabled_of_total()
    {
        var model = SnippetsPageStateModel.Evaluate(new SnippetsPageInput(
            TotalCount: 5,
            EnabledCount: 2,
            VisibleCount: 5,
            HasFolders: false,
            HasSelection: true));

        Assert.Equal(SnippetsPageState.Active, model.State);
        Assert.Contains("2", model.StatusLine);
        Assert.Contains("5", model.StatusLine);
    }

    [Fact]
    public void Active_state_without_selection_disables_editor_and_delete_with_reason_tooltips()
    {
        var model = SnippetsPageStateModel.Evaluate(new SnippetsPageInput(
            TotalCount: 2,
            EnabledCount: 2,
            VisibleCount: 2,
            HasFolders: false,
            HasSelection: false));

        Assert.Equal(SnippetsPageState.Active, model.State);
        Assert.False(model.EditorEnabled);
        Assert.False(string.IsNullOrWhiteSpace(model.EditorTooltip));
        Assert.False(model.DeleteEnabled);
        Assert.False(string.IsNullOrWhiteSpace(model.DeleteTooltip));
    }

    [Fact]
    public void Every_state_has_a_distinct_status_line()
    {
        var statuses = new[]
        {
            SnippetsPageStateModel.Evaluate(new SnippetsPageInput(0, 0, 0, false, false)).StatusLine,
            SnippetsPageStateModel.Evaluate(new SnippetsPageInput(3, 2, 0, false, false)).StatusLine,
            SnippetsPageStateModel.Evaluate(new SnippetsPageInput(3, 0, 3, false, true)).StatusLine,
            SnippetsPageStateModel.Evaluate(new SnippetsPageInput(1, 1, 1, false, true)).StatusLine,
            SnippetsPageStateModel.Evaluate(new SnippetsPageInput(3, 3, 3, false, true)).StatusLine,
            SnippetsPageStateModel.Evaluate(new SnippetsPageInput(3, 2, 3, false, true)).StatusLine,
        };

        Assert.Equal(statuses.Length, statuses.Distinct().Count());
    }

    [Fact]
    public void Out_of_range_counts_are_clamped_safely()
    {
        var negative = SnippetsPageStateModel.Evaluate(new SnippetsPageInput(-2, -1, -1, false, true));
        Assert.Equal(SnippetsPageState.Empty, negative.State);
        Assert.False(negative.EditorEnabled);

        var overflow = SnippetsPageStateModel.Evaluate(new SnippetsPageInput(2, 10, 10, false, true));
        Assert.Equal(SnippetsPageState.Active, overflow.State);
        Assert.Contains("2", overflow.StatusLine);
    }
}
