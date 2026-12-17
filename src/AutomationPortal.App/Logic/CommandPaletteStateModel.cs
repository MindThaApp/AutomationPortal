namespace AutomationPortal.App.Logic;

public enum CommandPaletteState
{
    EmptyCatalog,
    NoMatchesCanCreate,
    NoMatches,
    Ready
}

public enum CommandPalettePrimaryAction
{
    Close,
    CreateShortcut,
    ClearSearch,
    ChooseSelected
}

public sealed record CommandPaletteInput(
    int TotalCount,
    int MatchCount,
    string? Query,
    PaletteEntry? SelectedEntry,
    bool CanCreate);

public sealed record CommandPaletteModel(
    CommandPaletteState State,
    string StatusLine,
    CommandPalettePrimaryAction PrimaryAction,
    string PrimaryActionLabel,
    bool ShowList,
    bool ShowEmptyState,
    bool ShowEmptyActionButton,
    bool CanChooseSelected,
    bool CanEditSelected,
    bool CanNavigateList,
    bool CanClearSearch,
    string? CreateShortcutName);

/// <summary>
/// Explicit state model for <see cref="Dialogs.CommandPaletteWindow"/>: one honest status line,
/// one primary action, and controls that only enable when they take effect.
/// </summary>
public static class CommandPaletteStateModel
{
    public static CommandPaletteModel Evaluate(CommandPaletteInput input)
    {
        var total = Math.Max(0, input.TotalCount);
        var matches = Math.Clamp(input.MatchCount, 0, Math.Max(total, Math.Max(0, input.MatchCount)));
        var typed = (input.Query ?? "").Trim();

        if (matches == 0)
        {
            if (typed.Length == 0)
            {
                return new CommandPaletteModel(
                    State: CommandPaletteState.EmptyCatalog,
                    StatusLine: Strings.Get("CommandPaletteWindow_EmptyCatalog"),
                    PrimaryAction: CommandPalettePrimaryAction.Close,
                    PrimaryActionLabel: "",
                    ShowList: false,
                    ShowEmptyState: true,
                    ShowEmptyActionButton: false,
                    CanChooseSelected: false,
                    CanEditSelected: false,
                    CanNavigateList: false,
                    CanClearSearch: false,
                    CreateShortcutName: null);
            }

            if (input.CanCreate)
            {
                return new CommandPaletteModel(
                    State: CommandPaletteState.NoMatchesCanCreate,
                    StatusLine: Strings.Format("CommandPaletteWindow_CreateOnEnter", typed),
                    PrimaryAction: CommandPalettePrimaryAction.CreateShortcut,
                    PrimaryActionLabel: Strings.Format("CommandPaletteWindow_CreateShortcutButton", typed),
                    ShowList: false,
                    ShowEmptyState: true,
                    ShowEmptyActionButton: true,
                    CanChooseSelected: false,
                    CanEditSelected: false,
                    CanNavigateList: false,
                    CanClearSearch: true,
                    CreateShortcutName: typed);
            }

            return new CommandPaletteModel(
                State: CommandPaletteState.NoMatches,
                StatusLine: Strings.Format("CommandPaletteWindow_NothingCalled", typed),
                PrimaryAction: CommandPalettePrimaryAction.ClearSearch,
                PrimaryActionLabel: Strings.Get("CommandPaletteWindow_ClearSearch"),
                ShowList: false,
                ShowEmptyState: true,
                ShowEmptyActionButton: true,
                CanChooseSelected: false,
                CanEditSelected: false,
                CanNavigateList: false,
                CanClearSearch: true,
                CreateShortcutName: null);
        }

        var selected = input.SelectedEntry;
        return new CommandPaletteModel(
            State: CommandPaletteState.Ready,
            StatusLine: Strings.Get("CommandPaletteWindow_EnterRunOrOpen"),
            PrimaryAction: CommandPalettePrimaryAction.ChooseSelected,
            PrimaryActionLabel: selected?.Title ?? "",
            ShowList: true,
            ShowEmptyState: false,
            ShowEmptyActionButton: false,
            CanChooseSelected: selected is not null,
            CanEditSelected: selected is { Kind: PaletteKind.Shortcut },
            CanNavigateList: matches > 1,
            CanClearSearch: typed.Length > 0,
            CreateShortcutName: null);
    }
}
