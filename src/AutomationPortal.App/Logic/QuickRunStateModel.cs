namespace AutomationPortal.App.Logic;

public enum QuickRunState
{
    InputLocked,
    AskingAi,
    AnswerError,
    AnswerReady,
    LibraryEmpty,
    NoMatches,
    PresetReady,
    Ready,
    /// <summary>A part of the search failed and nothing else was found, so "nothing matched" may be wrong.</summary>
    SearchFailed
}

public enum QuickRunPrimaryAction
{
    Run,
    CopyAnswer,
    CreateShortcut,
    ClearSearch,
    TryAgain
}

public sealed record QuickRunInput(
    int TotalLibraryCount,
    int ResultCount,
    string? Query,
    string? LockedShortcutTitle,
    string? PresetText,
    bool IsAskingAi,
    bool HasAnswer,
    bool AnswerSucceeded,
    string? AnswerErrorMessage,
    string? AiProviderName,
    bool SearchFailed = false);

public sealed record QuickRunModel(
    QuickRunState State,
    string StatusLine,
    bool IsCautionStatus,
    QuickRunPrimaryAction PrimaryAction,
    bool ShowChip,
    string ChipText,
    bool ShowResults,
    bool ShowEmptyState,
    string EmptyStateActionLabel,
    string EmptyStateActionTooltip,
    bool ShowAnswerPanel,
    bool CanCopyAnswer,
    string CopyAnswerTooltip,
    string HintsText);

/// <summary>
/// Explicit state model for <see cref="Shell.QuickRunWindow"/>: one honest status line,
/// one primary action, and controls that only enable when they take effect.
/// </summary>
public static class QuickRunStateModel
{
    public const int MaxPresetChipLength = 28;

    public static QuickRunModel Evaluate(QuickRunInput input)
    {
        var model = EvaluateSearched(input);
        if (!input.SearchFailed || model.State is not (QuickRunState.LibraryEmpty or QuickRunState.NoMatches or QuickRunState.PresetReady or QuickRunState.Ready)) return model;
        model = model with { StatusLine = Strings.Get("QuickRunWindow_State_SearchFailed"), IsCautionStatus = true };
        return model.ShowResults ? model : model with
        {
            State = QuickRunState.SearchFailed, PrimaryAction = QuickRunPrimaryAction.TryAgain,
            EmptyStateActionLabel = Strings.Get("LibraryPage_Missing_Retry"), EmptyStateActionTooltip = Strings.Get("QuickRunWindow_TryAgain_Tip"),
        };
    }

    private static QuickRunModel EvaluateSearched(QuickRunInput input)
    {
        var totalLibrary = Math.Max(0, input.TotalLibraryCount);
        var resultCount = Math.Max(0, input.ResultCount);
        var query = (input.Query ?? "").Trim();
        var hasQuery = query.Length > 0;
        var lockedTitle = (input.LockedShortcutTitle ?? "").Trim();
        var isLocked = lockedTitle.Length > 0;
        var hasPreset = !string.IsNullOrWhiteSpace(input.PresetText);
        var presetChip = hasPreset ? FormatPresetChip(input.PresetText!) : "";
        var defaultHints = hasPreset
            ? Strings.Get("QuickRunWindow_PresetHints")
            : Strings.Get("QuickRunWindow_NormalHints");

        if (isLocked)
        {
            return new QuickRunModel(
                State: QuickRunState.InputLocked,
                StatusLine: string.Format(Strings.Get("QuickRunWindow_State_InputLocked"), lockedTitle),
                IsCautionStatus: false,
                PrimaryAction: QuickRunPrimaryAction.Run,
                ShowChip: true,
                ChipText: lockedTitle,
                ShowResults: true,
                ShowEmptyState: false,
                EmptyStateActionLabel: "",
                EmptyStateActionTooltip: "",
                ShowAnswerPanel: false,
                CanCopyAnswer: false,
                CopyAnswerTooltip: Strings.Get("QuickRunWindow_CopyAnswerDisabled_Tip"),
                HintsText: Strings.Get("QuickRunWindow_LockedHints"));
        }

        if (input.IsAskingAi)
        {
            var provider = string.IsNullOrWhiteSpace(input.AiProviderName) ? "AI" : input.AiProviderName.Trim();
            return new QuickRunModel(
                State: QuickRunState.AskingAi,
                StatusLine: string.Format(Strings.Get("QuickRunWindow_State_AskingAi"), provider),
                IsCautionStatus: false,
                PrimaryAction: QuickRunPrimaryAction.Run,
                ShowChip: hasPreset,
                ChipText: presetChip,
                ShowResults: resultCount > 0,
                ShowEmptyState: false,
                EmptyStateActionLabel: "",
                EmptyStateActionTooltip: "",
                ShowAnswerPanel: true,
                CanCopyAnswer: false,
                CopyAnswerTooltip: Strings.Get("QuickRunWindow_CopyAnswerAsking_Tip"),
                HintsText: Strings.Get("QuickRunWindow_AnswerHints"));
        }

        if (input.HasAnswer && !input.AnswerSucceeded)
        {
            var errorLine = string.IsNullOrWhiteSpace(input.AnswerErrorMessage)
                ? Strings.Get("QuickRunWindow_State_AnswerErrorGeneric")
                : input.AnswerErrorMessage.Trim();
            return new QuickRunModel(
                State: QuickRunState.AnswerError,
                StatusLine: errorLine,
                IsCautionStatus: true,
                PrimaryAction: QuickRunPrimaryAction.ClearSearch,
                ShowChip: hasPreset,
                ChipText: presetChip,
                ShowResults: resultCount > 0,
                ShowEmptyState: false,
                EmptyStateActionLabel: "",
                EmptyStateActionTooltip: "",
                ShowAnswerPanel: true,
                CanCopyAnswer: false,
                CopyAnswerTooltip: Strings.Get("QuickRunWindow_CopyAnswerError_Tip"),
                HintsText: Strings.Get("QuickRunWindow_AnswerHints"));
        }

        if (input.HasAnswer && input.AnswerSucceeded)
        {
            return new QuickRunModel(
                State: QuickRunState.AnswerReady,
                StatusLine: Strings.Get("QuickRunWindow_State_AnswerReady"),
                IsCautionStatus: false,
                PrimaryAction: QuickRunPrimaryAction.CopyAnswer,
                ShowChip: hasPreset,
                ChipText: presetChip,
                ShowResults: resultCount > 0,
                ShowEmptyState: false,
                EmptyStateActionLabel: "",
                EmptyStateActionTooltip: "",
                ShowAnswerPanel: true,
                CanCopyAnswer: true,
                CopyAnswerTooltip: Strings.Get("QuickRunWindow_CopyAnswer_Tip"),
                HintsText: Strings.Get("QuickRunWindow_AnswerHints"));
        }

        if (totalLibrary == 0 && resultCount == 0 && !hasQuery)
        {
            return new QuickRunModel(
                State: QuickRunState.LibraryEmpty,
                StatusLine: Strings.Get("QuickRunWindow_State_LibraryEmpty"),
                IsCautionStatus: false,
                PrimaryAction: QuickRunPrimaryAction.CreateShortcut,
                ShowChip: hasPreset,
                ChipText: presetChip,
                ShowResults: false,
                ShowEmptyState: true,
                EmptyStateActionLabel: Strings.Get("QuickRunWindow_Action_CreateShortcut"),
                EmptyStateActionTooltip: Strings.Get("QuickRunWindow_Action_CreateShortcut_Tip"),
                ShowAnswerPanel: false,
                CanCopyAnswer: false,
                CopyAnswerTooltip: Strings.Get("QuickRunWindow_CopyAnswerDisabled_Tip"),
                HintsText: defaultHints);
        }

        if (resultCount == 0)
        {
            var status = hasQuery
                ? string.Format(Strings.Get("QuickRunWindow_State_NoMatchesQuery"), query)
                : Strings.Get("QuickRunWindow_State_NoMatches");
            return new QuickRunModel(
                State: QuickRunState.NoMatches,
                StatusLine: status,
                IsCautionStatus: false,
                PrimaryAction: QuickRunPrimaryAction.ClearSearch,
                ShowChip: hasPreset,
                ChipText: presetChip,
                ShowResults: false,
                ShowEmptyState: true,
                EmptyStateActionLabel: Strings.Get("QuickRunWindow_Action_ClearSearch"),
                EmptyStateActionTooltip: Strings.Get("QuickRunWindow_Action_ClearSearch_Tip"),
                ShowAnswerPanel: false,
                CanCopyAnswer: false,
                CopyAnswerTooltip: Strings.Get("QuickRunWindow_CopyAnswerDisabled_Tip"),
                HintsText: defaultHints);
        }

        if (hasPreset)
        {
            return new QuickRunModel(
                State: QuickRunState.PresetReady,
                StatusLine: string.Format(Strings.Get("QuickRunWindow_State_PresetReady"), resultCount),
                IsCautionStatus: false,
                PrimaryAction: QuickRunPrimaryAction.Run,
                ShowChip: true,
                ChipText: presetChip,
                ShowResults: true,
                ShowEmptyState: false,
                EmptyStateActionLabel: "",
                EmptyStateActionTooltip: "",
                ShowAnswerPanel: false,
                CanCopyAnswer: false,
                CopyAnswerTooltip: Strings.Get("QuickRunWindow_CopyAnswerDisabled_Tip"),
                HintsText: defaultHints);
        }

        var readyStatus = resultCount == 1
            ? Strings.Get("QuickRunWindow_State_ReadySingle")
            : string.Format(Strings.Get("QuickRunWindow_State_Ready"), resultCount);
        return new QuickRunModel(
            State: QuickRunState.Ready,
            StatusLine: readyStatus,
            IsCautionStatus: false,
            PrimaryAction: QuickRunPrimaryAction.Run,
            ShowChip: false,
            ChipText: "",
            ShowResults: true,
            ShowEmptyState: false,
            EmptyStateActionLabel: "",
            EmptyStateActionTooltip: "",
            ShowAnswerPanel: false,
            CanCopyAnswer: false,
            CopyAnswerTooltip: Strings.Get("QuickRunWindow_CopyAnswerDisabled_Tip"),
            HintsText: defaultHints);
    }

    public static string FormatPresetChip(string presetText)
    {
        var oneLine = presetText.Replace('\r', ' ').Replace('\n', ' ').Trim();
        var truncated = oneLine.Length > MaxPresetChipLength
            ? oneLine[..MaxPresetChipLength] + "…"
            : oneLine;
        return string.Format(Strings.Get("QuickRunWindow_SelectedTextChip"), truncated);
    }
}
