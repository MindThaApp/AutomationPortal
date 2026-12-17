namespace AutomationPortal.App.Logic;

public enum QuickPanelState
{
    LibraryEmpty,
    NoPinnedShortcuts,
    AutomationsPaused,
    Running,
    PinnedOverflow,
    Ready
}

public enum QuickPanelPrimaryAction
{
    Record,
    OpenLibrary,
    ResumeAutomations,
    QuickRun
}

public sealed record QuickPanelInput(
    int TotalLibraryCount,
    int PinnedCount,
    int ShownCount,
    int RunningCount,
    bool AutomationsPaused,
    bool HasAutomations);

public sealed record QuickPanelModel(
    QuickPanelState State,
    string StatusLine,
    bool IsCautionStatus,
    QuickPanelPrimaryAction PrimaryAction,
    bool ShowTileList,
    bool ShowEmptyState,
    bool CanQuickRun,
    string QuickRunTooltip,
    bool CanPauseAutomations,
    string PauseButtonLabel,
    string PauseButtonTooltip,
    bool PauseButtonShowsResume);

/// <summary>
/// Explicit state model for <see cref="Shell.QuickPanelWindow"/>: one honest status line,
/// one primary action, and controls that only enable when they take effect.
/// </summary>
public static class QuickPanelStateModel
{
    public const int MaxPinnedTiles = 24;

    public static QuickPanelModel Evaluate(QuickPanelInput input)
    {
        var totalLibrary = Math.Max(0, input.TotalLibraryCount);
        var pinned = Math.Max(0, input.PinnedCount);
        var shown = Math.Clamp(input.ShownCount, 0, Math.Min(pinned, MaxPinnedTiles));
        var running = Math.Max(0, input.RunningCount);
        var paused = input.AutomationsPaused;
        var hasAutomations = input.HasAutomations;

        var canQuickRun = totalLibrary > 0;
        var quickRunTooltip = canQuickRun
            ? Strings.Get("QuickPanelWindow_QuickRun_Tip")
            : Strings.Get("QuickPanelWindow_QuickRunDisabledEmpty_Tip");

        var canPause = paused || hasAutomations;
        var pauseLabel = paused
            ? Strings.Get("QuickPanelWindow_ResumeAutomations")
            : Strings.Get("TrayService_PauseAutomations");
        var pauseTooltip = paused
            ? Strings.Get("QuickPanelWindow_ResumeAutomations_Tip")
            : hasAutomations
                ? Strings.Get("QuickPanelWindow_PauseAutomations_Tip")
                : Strings.Get("QuickPanelWindow_PauseDisabledNoAutomations_Tip");

        if (totalLibrary == 0)
        {
            return new QuickPanelModel(
                State: QuickPanelState.LibraryEmpty,
                StatusLine: Strings.Get("QuickPanelWindow_State_LibraryEmpty"),
                IsCautionStatus: false,
                PrimaryAction: QuickPanelPrimaryAction.Record,
                ShowTileList: false,
                ShowEmptyState: true,
                CanQuickRun: canQuickRun,
                QuickRunTooltip: quickRunTooltip,
                CanPauseAutomations: canPause,
                PauseButtonLabel: pauseLabel,
                PauseButtonTooltip: pauseTooltip,
                PauseButtonShowsResume: paused);
        }

        if (pinned == 0)
        {
            return new QuickPanelModel(
                State: QuickPanelState.NoPinnedShortcuts,
                StatusLine: Strings.Get("QuickPanelWindow_State_NoPinned"),
                IsCautionStatus: false,
                PrimaryAction: QuickPanelPrimaryAction.OpenLibrary,
                ShowTileList: false,
                ShowEmptyState: true,
                CanQuickRun: canQuickRun,
                QuickRunTooltip: quickRunTooltip,
                CanPauseAutomations: canPause,
                PauseButtonLabel: pauseLabel,
                PauseButtonTooltip: pauseTooltip,
                PauseButtonShowsResume: paused);
        }

        if (paused)
        {
            return new QuickPanelModel(
                State: QuickPanelState.AutomationsPaused,
                StatusLine: Strings.Get("QuickPanelWindow_State_AutomationsPaused"),
                IsCautionStatus: true,
                PrimaryAction: QuickPanelPrimaryAction.ResumeAutomations,
                ShowTileList: true,
                ShowEmptyState: false,
                CanQuickRun: canQuickRun,
                QuickRunTooltip: quickRunTooltip,
                CanPauseAutomations: canPause,
                PauseButtonLabel: pauseLabel,
                PauseButtonTooltip: pauseTooltip,
                PauseButtonShowsResume: true);
        }

        if (running > 0)
        {
            var runningStatus = running == 1
                ? Strings.Get("QuickPanelWindow_State_RunningOne")
                : Strings.Format("QuickPanelWindow_State_RunningMany", running);

            return new QuickPanelModel(
                State: QuickPanelState.Running,
                StatusLine: runningStatus,
                IsCautionStatus: false,
                PrimaryAction: QuickPanelPrimaryAction.QuickRun,
                ShowTileList: true,
                ShowEmptyState: false,
                CanQuickRun: canQuickRun,
                QuickRunTooltip: quickRunTooltip,
                CanPauseAutomations: canPause,
                PauseButtonLabel: pauseLabel,
                PauseButtonTooltip: pauseTooltip,
                PauseButtonShowsResume: false);
        }

        if (pinned > MaxPinnedTiles)
        {
            var shownCount = shown > 0 ? shown : MaxPinnedTiles;
            return new QuickPanelModel(
                State: QuickPanelState.PinnedOverflow,
                StatusLine: Strings.Format("QuickPanelWindow_State_PinnedOverflow", shownCount, pinned),
                IsCautionStatus: false,
                PrimaryAction: QuickPanelPrimaryAction.OpenLibrary,
                ShowTileList: true,
                ShowEmptyState: false,
                CanQuickRun: canQuickRun,
                QuickRunTooltip: quickRunTooltip,
                CanPauseAutomations: canPause,
                PauseButtonLabel: pauseLabel,
                PauseButtonTooltip: pauseTooltip,
                PauseButtonShowsResume: false);
        }

        var readyStatus = pinned == 1
            ? Strings.Get("QuickPanelWindow_State_ReadyOne")
            : Strings.Format("QuickPanelWindow_State_ReadyMany", pinned);

        return new QuickPanelModel(
            State: QuickPanelState.Ready,
            StatusLine: readyStatus,
            IsCautionStatus: false,
            PrimaryAction: QuickPanelPrimaryAction.QuickRun,
            ShowTileList: true,
            ShowEmptyState: false,
            CanQuickRun: canQuickRun,
            QuickRunTooltip: quickRunTooltip,
            CanPauseAutomations: canPause,
            PauseButtonLabel: pauseLabel,
            PauseButtonTooltip: pauseTooltip,
            PauseButtonShowsResume: false);
    }
}
