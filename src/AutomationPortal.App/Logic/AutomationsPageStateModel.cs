namespace AutomationPortal.App.Logic;

public enum AutomationsPageState
{
    Empty,
    PausedIndefinitely,
    PausedUntil,
    AllDisabled,
    HasProblems,
    Active,
    /// <summary>automations.json can't be saved right now (a newer version saved it, it is locked, or the library folder is gone).</summary>
    ReadOnly
}

public enum AutomationsPrimaryAction
{
    CreateFirst,
    ResumeAll,
    EnableAll,
    FixFirstProblem,
    CreateNew,
    None
}

public enum AutomationsBannerSeverity
{
    None,
    Info,
    Caution,
    Critical
}

public sealed record AutomationsPageInput(
    int TotalCount,
    int EnabledCount,
    int ProblemCount,
    bool AutomationsPaused,
    DateTimeOffset? AutomationsPausedUntil,
    DateTimeOffset Now,
    Guid? FirstProblemAutomationId = null,
    string? ReadOnlyReason = null,
    bool CanEnableAny = true);

public sealed record AutomationsPageModel(
    AutomationsPageState State,
    string StatusLine,
    AutomationsPrimaryAction PrimaryAction,
    string PrimaryActionLabel,
    string PrimaryActionTooltip,
    bool ShowStatusBanner,
    AutomationsBannerSeverity BannerSeverity,
    bool ShowPauseToggle,
    bool PauseToggleEnabled,
    bool PauseToggleChecked,
    string PauseToggleTooltip,
    bool ShowEmptyState,
    bool ShowList,
    bool NewAutomationIsPrimary,
    Guid? FirstProblemAutomationId,
    bool CanChange = true);

/// <summary>
/// Explicit state model for <see cref="Pages.AutomationsPage"/>: one honest status line,
/// one primary action, and controls that only appear or enable when they take effect.
/// </summary>
public static class AutomationsPageStateModel
{
    public static AutomationsPageModel Evaluate(AutomationsPageInput input)
    {
        var model = EvaluateWritable(input);
        // Automations from a newer version can't be turned on here, so there may be nothing the button could do.
        if (model.PrimaryAction == AutomationsPrimaryAction.EnableAll && !input.CanEnableAny)
            model = model with { PrimaryAction = AutomationsPrimaryAction.None, PrimaryActionLabel = "", PrimaryActionTooltip = "" };
        if (input.ReadOnlyReason is not { } why) return model;
        // The reason is the status line, and there is no button for it: nothing on this page can fix it. Pausing is a setting, so it still works.
        return model with
        {
            State = AutomationsPageState.ReadOnly, StatusLine = why, PrimaryAction = AutomationsPrimaryAction.None, PrimaryActionLabel = "", PrimaryActionTooltip = "",
            ShowStatusBanner = true, BannerSeverity = AutomationsBannerSeverity.Caution, ShowEmptyState = false, NewAutomationIsPrimary = false,
            FirstProblemAutomationId = null, CanChange = false,
        };
    }

    private static AutomationsPageModel EvaluateWritable(AutomationsPageInput input)
    {
        var total = Math.Max(0, input.TotalCount);
        var enabled = Math.Clamp(input.EnabledCount, 0, total);
        var problems = Math.Clamp(input.ProblemCount, 0, enabled);
        var isPaused = TrayMenuLogic.IsPaused(input.AutomationsPaused, input.AutomationsPausedUntil, input.Now);

        if (total == 0)
        {
            return new AutomationsPageModel(
                State: AutomationsPageState.Empty,
                StatusLine: Strings.Get("AutomationsPage_State_Empty"),
                PrimaryAction: AutomationsPrimaryAction.CreateFirst,
                PrimaryActionLabel: Strings.Get("AutomationsPage_CreateFirst"),
                PrimaryActionTooltip: Strings.Get("AutomationsPage_NewAutomation_Tip"),
                ShowStatusBanner: false,
                BannerSeverity: AutomationsBannerSeverity.None,
                ShowPauseToggle: false,
                PauseToggleEnabled: false,
                PauseToggleChecked: false,
                PauseToggleTooltip: Strings.Get("AutomationsPage_PauseDisabledEmpty_Tip"),
                ShowEmptyState: true,
                ShowList: false,
                NewAutomationIsPrimary: false,
                FirstProblemAutomationId: null);
        }

        if (isPaused)
        {
            var hasUntil = input.AutomationsPausedUntil is not null;
            var status = hasUntil
                ? Strings.Format("AutomationsPage_State_PausedUntil", TrayMenuLogic.DescribeUntil(input.AutomationsPausedUntil!.Value, input.Now))
                : Strings.Get("AutomationsPage_State_PausedIndefinitely");

            return new AutomationsPageModel(
                State: hasUntil ? AutomationsPageState.PausedUntil : AutomationsPageState.PausedIndefinitely,
                StatusLine: status,
                PrimaryAction: AutomationsPrimaryAction.ResumeAll,
                PrimaryActionLabel: Strings.Get("AutomationsPage_ResumeAll"),
                PrimaryActionTooltip: Strings.Get("AutomationsPage_ResumeAll_Tip"),
                ShowStatusBanner: true,
                BannerSeverity: AutomationsBannerSeverity.Caution,
                ShowPauseToggle: true,
                PauseToggleEnabled: true,
                PauseToggleChecked: true,
                PauseToggleTooltip: Strings.Get("AutomationsPage_StopsEveryAutomationFrom_Tip"),
                ShowEmptyState: false,
                ShowList: true,
                NewAutomationIsPrimary: false,
                FirstProblemAutomationId: null);
        }

        if (enabled == 0)
        {
            return new AutomationsPageModel(
                State: AutomationsPageState.AllDisabled,
                StatusLine: Strings.Get("AutomationsPage_State_AllDisabled"),
                PrimaryAction: AutomationsPrimaryAction.EnableAll,
                PrimaryActionLabel: Strings.Get("AutomationsPage_TurnAllOn"),
                PrimaryActionTooltip: Strings.Get("AutomationsPage_TurnAllOn_Tip"),
                ShowStatusBanner: true,
                BannerSeverity: AutomationsBannerSeverity.Info,
                ShowPauseToggle: true,
                PauseToggleEnabled: false,
                PauseToggleChecked: false,
                PauseToggleTooltip: Strings.Get("AutomationsPage_PauseDisabledNoneEnabled_Tip"),
                ShowEmptyState: false,
                ShowList: true,
                NewAutomationIsPrimary: false,
                FirstProblemAutomationId: null);
        }

        if (problems > 0)
        {
            var status = problems == 1
                ? Strings.Get("AutomationsPage_State_OneProblem")
                : Strings.Format("AutomationsPage_State_ManyProblems", problems);

            return new AutomationsPageModel(
                State: AutomationsPageState.HasProblems,
                StatusLine: status,
                PrimaryAction: AutomationsPrimaryAction.FixFirstProblem,
                PrimaryActionLabel: Strings.Get("AutomationsPage_FixAutomation"),
                PrimaryActionTooltip: Strings.Get("AutomationsPage_FixAutomation_Tip"),
                ShowStatusBanner: true,
                BannerSeverity: AutomationsBannerSeverity.Critical,
                ShowPauseToggle: true,
                PauseToggleEnabled: true,
                PauseToggleChecked: false,
                PauseToggleTooltip: Strings.Get("AutomationsPage_StopsEveryAutomationFrom_Tip"),
                ShowEmptyState: false,
                ShowList: true,
                NewAutomationIsPrimary: false,
                FirstProblemAutomationId: input.FirstProblemAutomationId);
        }

        var activeStatus = enabled == total
            ? (total == 1
                ? Strings.Get("AutomationsPage_State_OneActive")
                : Strings.Format("AutomationsPage_State_AllActive", total))
            : Strings.Format("AutomationsPage_State_SomeActive", enabled, total);

        return new AutomationsPageModel(
            State: AutomationsPageState.Active,
            StatusLine: activeStatus,
            PrimaryAction: AutomationsPrimaryAction.CreateNew,
            PrimaryActionLabel: Strings.Get("AutomationsPage_NewAutomation"),
            PrimaryActionTooltip: Strings.Get("AutomationsPage_NewAutomation_Tip"),
            ShowStatusBanner: false,
            BannerSeverity: AutomationsBannerSeverity.None,
            ShowPauseToggle: true,
            PauseToggleEnabled: true,
            PauseToggleChecked: false,
            PauseToggleTooltip: Strings.Get("AutomationsPage_StopsEveryAutomationFrom_Tip"),
            ShowEmptyState: false,
            ShowList: true,
            NewAutomationIsPrimary: true,
            FirstProblemAutomationId: null);
    }
}
