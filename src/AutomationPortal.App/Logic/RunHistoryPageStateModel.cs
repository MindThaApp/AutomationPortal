namespace AutomationPortal.App.Logic;

public enum RunHistoryPageState
{
    NoRunsYet,
    FilteredEmpty,
    ShowingFiltered,
    ShowingAll,
    /// <summary>No run could be read, so the page can't say whether there are any.</summary>
    Unreadable
}

public enum RunHistoryPrimaryAction
{
    None,
    OpenShortcuts,
    ClearFilters,
    TryAgain
}

public sealed record RunHistoryPageInput(
    int TotalCount,
    int VisibleCount,
    bool HasActiveFilters,
    string? SummaryOverride = null,
    int DamagedLines = 0,
    string? FileProblem = null);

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
    string EmptyBody,
    bool ShowTryAgainButton = false);

/// <summary>
/// Explicit state model for <see cref="Pages.RunHistoryPage"/>: one honest status line,
/// one primary action, and controls that only enable when they take effect.
/// </summary>
public static class RunHistoryPageStateModel
{
    public static RunHistoryPageModel Evaluate(RunHistoryPageInput input)
    {
        var model = EvaluateReadable(input);
        if (input.DamagedLines <= 0 && input.FileProblem is null) return model;
        var unread = Strings.Get("RunHistoryPage_State_Unread");
        // Nothing is cleared while a file can't be opened: it would go unseen, or the clearing would stop halfway. Damaged lines can be cleared away.
        var canClear = input.FileProblem is null;
        if (model.State != RunHistoryPageState.NoRunsYet)
        {
            model = model with { StatusLine = model.StatusLine + " " + Strings.Get("RunHistoryPage_State_SomeUnread") };
            return canClear ? model : model with { ClearHistoryEnabled = false, ClearHistoryTooltip = unread + ": " + input.FileProblem };
        }
        return model with
        {
            State = RunHistoryPageState.Unreadable, StatusLine = unread, PrimaryAction = RunHistoryPrimaryAction.TryAgain,
            PrimaryActionLabel = Strings.Get("LibraryPage_Missing_Retry"), PrimaryActionTooltip = Strings.Get("RunHistoryPage_TryAgain_Tip"),
            ShowOpenShortcutsButton = false, OpenShortcutsIsPrimary = false, ShowTryAgainButton = true, FiltersTooltip = unread,
            ClearHistoryEnabled = canClear, ClearHistoryTooltip = canClear ? Strings.Get("RunHistoryPage_More_Tip") : unread,
            EmptyTitle = unread, EmptyBody = input.FileProblem ?? Strings.Get("RunHistoryPage_State_Damaged"),
        };
    }

    private static RunHistoryPageModel EvaluateReadable(RunHistoryPageInput input)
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
