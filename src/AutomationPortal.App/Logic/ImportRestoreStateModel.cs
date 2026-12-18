namespace AutomationPortal.App.Logic;

/// <summary>Explicit states for the backup restore flow in <see cref="Dialogs.ImportRestore"/>.</summary>
public enum ImportRestoreState
{
    Idle,
    Reading,
    ReadFailed,
    EmptyBackup,
    NoneSelected,
    ReadyToRestore,
    Restoring,
    Completed,
    CompletedWithErrors,
}

/// <summary>Single primary action appropriate for each <see cref="ImportRestoreState"/>.</summary>
public enum ImportRestorePrimaryAction
{
    None,
    ChooseBackup,
    SelectAll,
    AddSelected,
    Close,
}

/// <summary>Raw inputs evaluated by <see cref="ImportRestoreStateModel"/>.</summary>
public sealed record ImportRestoreInput(
    bool HasBackup = false,
    bool IsReading = false,
    string? ReadError = null,
    int TotalCount = 0,
    int SelectedCount = 0,
    bool IsRestoring = false,
    int RestoredCount = 0,
    int FailedCount = 0,
    string? LastError = null);

/// <summary>Resolved UI state for the backup restore dialog: one honest status line, one primary action, and explicit control enablement.</summary>
public sealed record ImportRestoreViewState(
    ImportRestoreState State,
    string StatusLine,
    ImportRestorePrimaryAction PrimaryAction,
    string? PrimaryActionLabel,
    bool CanAddSelected,
    string? AddDisabledReason,
    bool CanToggleSelection,
    bool CanSelectAll,
    bool CanSelectNone,
    bool CanChooseBackup,
    bool CanCancel,
    bool ShowShortcutList);

/// <summary>Pure state model for <see cref="Dialogs.ImportRestore"/>.</summary>
public static class ImportRestoreStateModel
{
    public static ImportRestoreViewState Evaluate(ImportRestoreInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        var total = Math.Max(0, input.TotalCount);
        var selected = Math.Clamp(input.SelectedCount, 0, total);
        var restored = Math.Max(0, input.RestoredCount);
        var failed = Math.Max(0, input.FailedCount);
        var readError = input.ReadError?.Trim();
        var lastError = input.LastError?.Trim();

        if (input.IsReading)
        {
            return new ImportRestoreViewState(
                State: ImportRestoreState.Reading,
                StatusLine: "Reading shortcuts from the selected backup…",
                PrimaryAction: ImportRestorePrimaryAction.None,
                PrimaryActionLabel: null,
                CanAddSelected: false,
                AddDisabledReason: "Wait until the backup finishes loading.",
                CanToggleSelection: false,
                CanSelectAll: false,
                CanSelectNone: false,
                CanChooseBackup: false,
                CanCancel: true,
                ShowShortcutList: false);
        }

        if (!string.IsNullOrEmpty(readError))
        {
            return new ImportRestoreViewState(
                State: ImportRestoreState.ReadFailed,
                StatusLine: $"Couldn't open the backup: {readError}",
                PrimaryAction: ImportRestorePrimaryAction.ChooseBackup,
                PrimaryActionLabel: "Choose another backup",
                CanAddSelected: false,
                AddDisabledReason: "The selected backup could not be opened.",
                CanToggleSelection: false,
                CanSelectAll: false,
                CanSelectNone: false,
                CanChooseBackup: true,
                CanCancel: true,
                ShowShortcutList: false);
        }

        if (input.IsRestoring)
        {
            var status = selected > 0
                ? $"Adding {CountLabel(selected)} to your library…"
                : "Adding selected shortcuts to your library…";
            return new ImportRestoreViewState(
                State: ImportRestoreState.Restoring,
                StatusLine: status,
                PrimaryAction: ImportRestorePrimaryAction.None,
                PrimaryActionLabel: null,
                CanAddSelected: false,
                AddDisabledReason: "Restore is already in progress.",
                CanToggleSelection: false,
                CanSelectAll: false,
                CanSelectNone: false,
                CanChooseBackup: false,
                CanCancel: false,
                ShowShortcutList: total > 0);
        }

        if (restored > 0 || failed > 0)
        {
            if (failed > 0)
            {
                var detail = !string.IsNullOrEmpty(lastError) ? $" ({lastError})" : "";
                var status = restored > 0
                    ? $"Added {CountLabel(restored)}, but {failed} couldn't be added{detail}."
                    : $"Couldn't add {CountLabel(failed)}{detail}.";
                return new ImportRestoreViewState(
                    State: ImportRestoreState.CompletedWithErrors,
                    StatusLine: status,
                    PrimaryAction: ImportRestorePrimaryAction.Close,
                    PrimaryActionLabel: "Close",
                    CanAddSelected: false,
                    AddDisabledReason: "Restore has already finished.",
                    CanToggleSelection: false,
                    CanSelectAll: false,
                    CanSelectNone: false,
                    CanChooseBackup: true,
                    CanCancel: true,
                    ShowShortcutList: total > 0);
            }

            return new ImportRestoreViewState(
                State: ImportRestoreState.Completed,
                StatusLine: $"{CountLabel(restored)} {(restored == 1 ? "was" : "were")} added to your library.",
                PrimaryAction: ImportRestorePrimaryAction.Close,
                PrimaryActionLabel: "Close",
                CanAddSelected: false,
                AddDisabledReason: "Restore has already finished.",
                CanToggleSelection: false,
                CanSelectAll: false,
                CanSelectNone: false,
                CanChooseBackup: true,
                CanCancel: true,
                ShowShortcutList: total > 0);
        }

        if (!input.HasBackup)
        {
            return new ImportRestoreViewState(
                State: ImportRestoreState.Idle,
                StatusLine: "Choose a backup zip to see the shortcuts inside.",
                PrimaryAction: ImportRestorePrimaryAction.ChooseBackup,
                PrimaryActionLabel: "Choose backup",
                CanAddSelected: false,
                AddDisabledReason: "Choose a backup file first.",
                CanToggleSelection: false,
                CanSelectAll: false,
                CanSelectNone: false,
                CanChooseBackup: true,
                CanCancel: true,
                ShowShortcutList: false);
        }

        if (total == 0)
        {
            return new ImportRestoreViewState(
                State: ImportRestoreState.EmptyBackup,
                StatusLine: "That zip has no shortcuts in it. Choose a backup made with \"Back up library now\".",
                PrimaryAction: ImportRestorePrimaryAction.ChooseBackup,
                PrimaryActionLabel: "Choose another backup",
                CanAddSelected: false,
                AddDisabledReason: "This backup contains no shortcuts to add.",
                CanToggleSelection: false,
                CanSelectAll: false,
                CanSelectNone: false,
                CanChooseBackup: true,
                CanCancel: true,
                ShowShortcutList: false);
        }

        if (selected == 0)
        {
            return new ImportRestoreViewState(
                State: ImportRestoreState.NoneSelected,
                StatusLine: $"0 of {CountLabel(total)} ticked. Tick at least one shortcut to add.",
                PrimaryAction: ImportRestorePrimaryAction.SelectAll,
                PrimaryActionLabel: "Select all",
                CanAddSelected: false,
                AddDisabledReason: "Tick at least one shortcut to add.",
                CanToggleSelection: true,
                CanSelectAll: true,
                CanSelectNone: false,
                CanChooseBackup: true,
                CanCancel: true,
                ShowShortcutList: true);
        }

        return new ImportRestoreViewState(
            State: ImportRestoreState.ReadyToRestore,
            StatusLine: $"{selected} of {CountLabel(total)} ticked. Nothing in your library will be replaced.",
            PrimaryAction: ImportRestorePrimaryAction.AddSelected,
            PrimaryActionLabel: "Add them",
            CanAddSelected: true,
            AddDisabledReason: null,
            CanToggleSelection: true,
            CanSelectAll: selected < total,
            CanSelectNone: true,
            CanChooseBackup: true,
            CanCancel: true,
            ShowShortcutList: true);
    }

    private static string CountLabel(int count) => count == 1 ? "1 shortcut" : $"{count} shortcuts";
}
