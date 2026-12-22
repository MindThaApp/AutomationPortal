namespace AutomationPortal.App.Logic;

public enum SnippetsPageState
{
    Empty,
    FilteredEmpty,
    AllDisabled,
    Active,
    /// <summary>snippets.json can't be saved right now: the snippets are shown and keep working, nothing can be changed.</summary>
    ReadOnly
}

public enum SnippetsPrimaryAction
{
    AddStarters,
    ClearFilter,
    EnableAll,
    CreateNew,
    None
}

public enum SnippetsBannerSeverity
{
    None,
    Info,
    Caution
}

public sealed record SnippetsPageInput(
    int TotalCount,
    int EnabledCount,
    int VisibleCount,
    bool HasFolders,
    bool HasSelection,
    string? ReadOnlyReason = null,
    bool HasUnsavedText = false,
    /// <summary>Why the text in the editor couldn't be saved (the snippets file couldn't be written), while that notice is open; else null.</summary>
    string? NotSavedReason = null);

public sealed record SnippetsPageModel(
    SnippetsPageState State,
    string StatusLine,
    SnippetsPrimaryAction PrimaryAction,
    string PrimaryActionLabel,
    string PrimaryActionTooltip,
    bool ShowStatusBanner,
    SnippetsBannerSeverity BannerSeverity,
    bool ShowEmptyState,
    bool ShowFilteredEmptyState,
    bool ShowMainGrid,
    bool ShowList,
    bool ShowFolderFilter,
    bool EditorEnabled,
    string? EditorTooltip,
    bool DeleteEnabled,
    string DeleteTooltip,
    bool NewSnippetIsPrimary,
    bool CanChange = true)
{
    /// <summary>
    /// Why the on/off switches of the rows can't work now, or null. A switch saves the same file, so while a save failed it can only fail too:
    /// the switches are off with that reason until Save again works, the text is discarded, or the list is read again and can be saved.
    /// </summary>
    public string? RowToggleReason { get; init; }
}

/// <summary>
/// Explicit state model for <see cref="Pages.SnippetsPage"/>: one honest status line,
/// one primary action, and controls that only appear or enable when they take effect.
/// </summary>
public static class SnippetsPageStateModel
{
    public static SnippetsPageModel Evaluate(SnippetsPageInput input)
    {
        var model = EvaluateWritable(input);
        if (input.ReadOnlyReason is { } reason) model = ReadOnly(model, reason);
        model = model with { RowToggleReason = input.ReadOnlyReason ?? input.NotSavedReason };
        // Text that isn't saved yet stays in reach (to select, copy or save again), whatever else the page can or can't do.
        return input.HasUnsavedText ? model with { ShowEmptyState = false, ShowMainGrid = true, EditorEnabled = true, EditorTooltip = null } : model;
    }

    private static SnippetsPageModel ReadOnly(SnippetsPageModel model, string why)
    {
        // The reason is the status line, and there is no button for it: nothing on this page can fix it.
        return model with
        {
            State = SnippetsPageState.ReadOnly, StatusLine = why, PrimaryAction = SnippetsPrimaryAction.None, PrimaryActionLabel = "", PrimaryActionTooltip = "",
            ShowStatusBanner = true, BannerSeverity = SnippetsBannerSeverity.Caution, ShowEmptyState = false,
            EditorEnabled = false, EditorTooltip = why, DeleteEnabled = false, DeleteTooltip = why, NewSnippetIsPrimary = false, CanChange = false,
        };
    }

    private static SnippetsPageModel EvaluateWritable(SnippetsPageInput input)
    {
        var total = Math.Max(0, input.TotalCount);
        var enabled = Math.Clamp(input.EnabledCount, 0, total);
        var visible = Math.Clamp(input.VisibleCount, 0, total);
        var hasSelection = visible > 0 && input.HasSelection;

        if (total == 0)
        {
            return new SnippetsPageModel(
                State: SnippetsPageState.Empty,
                StatusLine: Strings.Get("SnippetsPage_State_Empty"),
                PrimaryAction: SnippetsPrimaryAction.AddStarters,
                PrimaryActionLabel: Strings.Get("SnippetsPage_AddDateAndAddr"),
                PrimaryActionTooltip: Strings.Get("SnippetsPage_AddsASnippetFor_Tip"),
                ShowStatusBanner: false,
                BannerSeverity: SnippetsBannerSeverity.None,
                ShowEmptyState: true,
                ShowFilteredEmptyState: false,
                ShowMainGrid: false,
                ShowList: false,
                ShowFolderFilter: false,
                EditorEnabled: false,
                EditorTooltip: Strings.Get("SnippetsPage_EditorDisabledEmpty_Tip"),
                DeleteEnabled: false,
                DeleteTooltip: Strings.Get("SnippetsPage_DeleteDisabledEmpty_Tip"),
                NewSnippetIsPrimary: false);
        }

        if (visible == 0)
        {
            return new SnippetsPageModel(
                State: SnippetsPageState.FilteredEmpty,
                StatusLine: Strings.Format("SnippetsPage_State_FilteredEmpty", total),
                PrimaryAction: SnippetsPrimaryAction.ClearFilter,
                PrimaryActionLabel: Strings.Get("SnippetsPage_ClearFilter"),
                PrimaryActionTooltip: Strings.Get("SnippetsPage_ClearFilter_Tip"),
                ShowStatusBanner: false,
                BannerSeverity: SnippetsBannerSeverity.None,
                ShowEmptyState: false,
                ShowFilteredEmptyState: true,
                ShowMainGrid: true,
                ShowList: false,
                ShowFolderFilter: input.HasFolders,
                EditorEnabled: false,
                EditorTooltip: Strings.Get("SnippetsPage_EditorDisabledNoSelection_Tip"),
                DeleteEnabled: false,
                DeleteTooltip: Strings.Get("SnippetsPage_DeleteDisabledEmpty_Tip"),
                NewSnippetIsPrimary: false);
        }

        var editorTooltip = hasSelection ? null : Strings.Get("SnippetsPage_EditorDisabledNoSelection_Tip");
        var deleteTooltip = hasSelection
            ? Strings.Get("SnippetsPage_DeleteSnippet_Tip")
            : Strings.Get("SnippetsPage_DeleteDisabledEmpty_Tip");

        if (enabled == 0)
        {
            return new SnippetsPageModel(
                State: SnippetsPageState.AllDisabled,
                StatusLine: Strings.Get("SnippetsPage_State_AllDisabled"),
                PrimaryAction: SnippetsPrimaryAction.EnableAll,
                PrimaryActionLabel: Strings.Get("SnippetsPage_TurnAllOn"),
                PrimaryActionTooltip: Strings.Get("SnippetsPage_TurnAllOn_Tip"),
                ShowStatusBanner: true,
                BannerSeverity: SnippetsBannerSeverity.Caution,
                ShowEmptyState: false,
                ShowFilteredEmptyState: false,
                ShowMainGrid: true,
                ShowList: true,
                ShowFolderFilter: input.HasFolders,
                EditorEnabled: hasSelection,
                EditorTooltip: editorTooltip,
                DeleteEnabled: hasSelection,
                DeleteTooltip: deleteTooltip,
                NewSnippetIsPrimary: false);
        }

        var statusLine = enabled == total
            ? (enabled == 1
                ? Strings.Get("SnippetsPage_State_ActiveSingle")
                : Strings.Format("SnippetsPage_State_ActiveAll", enabled))
            : Strings.Format("SnippetsPage_State_ActivePartial", enabled, total);

        return new SnippetsPageModel(
            State: SnippetsPageState.Active,
            StatusLine: statusLine,
            PrimaryAction: SnippetsPrimaryAction.CreateNew,
            PrimaryActionLabel: Strings.Get("SnippetsPage_NewSnippet"),
            PrimaryActionTooltip: Strings.Get("SnippetsPage_NewSnippet_Tip"),
            ShowStatusBanner: false,
            BannerSeverity: SnippetsBannerSeverity.None,
            ShowEmptyState: false,
            ShowFilteredEmptyState: false,
            ShowMainGrid: true,
            ShowList: true,
            ShowFolderFilter: input.HasFolders,
            EditorEnabled: hasSelection,
            EditorTooltip: editorTooltip,
            DeleteEnabled: hasSelection,
            DeleteTooltip: deleteTooltip,
            NewSnippetIsPrimary: true);
    }
}
