namespace AutomationPortal.App.Logic;

public enum RunHistoryPageState
{
    NoRunsYet,
    FilteredEmpty,
    ShowingFiltered,
    ShowingAll
}

public enum RunHistoryPrimaryAction
{
    None,
    OpenShortcuts,
    ClearFilters
}

public sealed record RunHistoryPageInput(
    int TotalCount,
    int VisibleCount,
    bool HasActiveFilters,
    string? SummaryOverride = null);

public sealed record RunHistoryPageModel(
    RunHistoryPageState State,
    string StatusLine,
    RunHistoryPrimaryAction PrimaryAction,
    string PrimaryActionLabel,
    string PrimaryActionTooltip,
    bool ShowContentGrid,
    bool ShowEmptyState,
    bool ShowClearFiltersButton,
    bool ShowOpenShortcutsButton,
    bool OpenShortcutsIsPrimary,
    bool FiltersEnabled,
    string? FiltersTooltip,
    bool ClearHistoryEnabled,
    string ClearHistoryTooltip,
    string EmptyTitle,
    string EmptyBody);

/// <summary>
/// Explicit state model for <see cref="Pages.RunHistoryPage"/>: one honest status line,
/// one primary action, and controls that only enable when they take effect.
/// </summary>
public static class RunHistoryPageStateModel
{
    public static RunHistoryPageModel Evaluate(RunHistoryPageInput input)
    {
        var total = Math.Max(0, input.TotalCount);
        var visible = Math.Clamp(input.VisibleCount, 0, total);

        if (total == 0)
        {
            return new RunHistoryPageModel(
                State: RunHistoryPageState.NoRunsYet,
                StatusLine: Strings.Get("RunHistoryPage_State_NoRunsYet"),
                PrimaryAction: RunHistoryPrimaryAction.OpenShortcuts,
                PrimaryActionLabel: Strings.Get("RunHistoryPage_OpenShortcuts"),
                PrimaryActionTooltip: Strings.Get("RunHistoryPage_OpenShortcutsTip"),
                ShowContentGrid: false,
                ShowEmptyState: true,
                ShowClearFiltersButton: false,
                ShowOpenShortcutsButton: true,
                OpenShortcutsIsPrimary: true,
                FiltersEnabled: false,
                FiltersTooltip: Strings.Get("RunHistoryPage_FiltersDisabledEmpty_Tip"),
                ClearHistoryEnabled: false,
                ClearHistoryTooltip: Strings.Get("RunHistoryPage_ClearDisabledEmpty_Tip"),
                EmptyTitle: Strings.Get("RunHistoryPage_NothingHasRunYet"),
                EmptyBody: Strings.Get("RunHistoryPage_WhenYouRunA"));
        }

        if (visible == 0)
        {
            return new RunHistoryPageModel(
                State: RunHistoryPageState.FilteredEmpty,
                StatusLine: Strings.Format("RunHistoryPage_State_FilteredEmpty", total),
                PrimaryAction: RunHistoryPrimaryAction.ClearFilters,
                PrimaryActionLabel: Strings.Get("RunHistoryPage_ClearFilters"),
                PrimaryActionTooltip: Strings.Get("RunHistoryPage_ClearFilters_Tip"),
                ShowContentGrid: false,
                ShowEmptyState: true,
                ShowClearFiltersButton: true,
                ShowOpenShortcutsButton: false,
                OpenShortcutsIsPrimary: false,
                FiltersEnabled: true,
                FiltersTooltip: null,
                ClearHistoryEnabled: true,
                ClearHistoryTooltip: Strings.Get("RunHistoryPage_More_Tip"),
                EmptyTitle: Strings.Get("RunHistoryPage_NoRunsMatch"),
                EmptyBody: Strings.Get("RunHistoryPage_TryADifferentSearch"));
        }

        if (input.HasActiveFilters)
        {
            return new RunHistoryPageModel(
                State: RunHistoryPageState.ShowingFiltered,
                StatusLine: Strings.Format("RunHistoryPage_State_ShowingFiltered", visible, total),
                PrimaryAction: RunHistoryPrimaryAction.None,
                PrimaryActionLabel: "",
                PrimaryActionTooltip: "",
                ShowContentGrid: true,
                ShowEmptyState: false,
                ShowClearFiltersButton: false,
                ShowOpenShortcutsButton: false,
                OpenShortcutsIsPrimary: false,
                FiltersEnabled: true,
                FiltersTooltip: null,
                ClearHistoryEnabled: true,
                ClearHistoryTooltip: Strings.Get("RunHistoryPage_More_Tip"),
                EmptyTitle: "",
                EmptyBody: "");
        }

        var statusLine = !string.IsNullOrWhiteSpace(input.SummaryOverride)
            ? input.SummaryOverride
            : visible == 1
                ? Strings.Get("RunHistoryPage_State_OneRun")
                : Strings.Format("RunHistoryPage_State_ManyRuns", visible);

        return new RunHistoryPageModel(
            State: RunHistoryPageState.ShowingAll,
            StatusLine: statusLine,
            PrimaryAction: RunHistoryPrimaryAction.None,
            PrimaryActionLabel: "",
            PrimaryActionTooltip: "",
            ShowContentGrid: true,
            ShowEmptyState: false,
            ShowClearFiltersButton: false,
            ShowOpenShortcutsButton: false,
            OpenShortcutsIsPrimary: false,
            FiltersEnabled: true,
            FiltersTooltip: null,
            ClearHistoryEnabled: true,
            ClearHistoryTooltip: Strings.Get("RunHistoryPage_More_Tip"),
            EmptyTitle: "",
            EmptyBody: "");
    }
}
