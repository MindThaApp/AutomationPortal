namespace AutomationPortal.App.Logic;

/// <summary>Explicit UI state of the Pick Shortcut dialog.</summary>
public enum PickShortcutDialogState
{
    NoItems,
    NoShortcuts,
    NoSelection,
    Ready,
}

/// <summary>The single primary action available in the current Pick Shortcut dialog state.</summary>
public enum PickShortcutDialogPrimaryAction
{
    None,
    RunShortcut,
    Close,
}

/// <summary>Input snapshot used to evaluate the Pick Shortcut dialog state.</summary>
public sealed record PickShortcutDialogInput(
    int ItemCount,
    string ItemsSummary,
    int ShortcutCount,
    string? SelectedShortcutName = null);

/// <summary>Explicit, unit-tested UI state for the Pick Shortcut dialog.</summary>
public sealed record PickShortcutDialogViewState(
    PickShortcutDialogState State,
    string StatusLine,
    string? ItemsSummaryLine,
    bool ShowItemsSummary,
    bool ShowShortcutList,
    bool CanSelectShortcut,
    bool ShowEmptyShortcutsNotice,
    bool ShowPrimaryButton,
    string? PrimaryButtonText,
    bool CanRunShortcut,
    string? RunDisabledReason,
    string SecondaryButtonText,
    PickShortcutDialogPrimaryAction PrimaryAction);

/// <summary>Computes the honest status line, primary action, and valid controls for every Pick Shortcut dialog state.</summary>
public static class PickShortcutDialogStateModel
{
    public static PickShortcutDialogViewState Evaluate(PickShortcutDialogInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        var summary = string.IsNullOrWhiteSpace(input.ItemsSummary) ? null : input.ItemsSummary.Trim();

        if (input.ItemCount <= 0)
        {
            return new PickShortcutDialogViewState(
                State: PickShortcutDialogState.NoItems,
                StatusLine: "No files or folders were provided to run a shortcut on.",
                ItemsSummaryLine: null,
                ShowItemsSummary: false,
                ShowShortcutList: false,
                CanSelectShortcut: false,
                ShowEmptyShortcutsNotice: false,
                ShowPrimaryButton: false,
                PrimaryButtonText: null,
                CanRunShortcut: false,
                RunDisabledReason: "No files or folders were provided.",
                SecondaryButtonText: "Close",
                PrimaryAction: PickShortcutDialogPrimaryAction.Close);
        }

        if (input.ShortcutCount <= 0)
        {
            return new PickShortcutDialogViewState(
                State: PickShortcutDialogState.NoShortcuts,
                StatusLine: "You don't have any shortcuts yet. Create a shortcut in Automation Portal first.",
                ItemsSummaryLine: summary,
                ShowItemsSummary: summary is not null,
                ShowShortcutList: false,
                CanSelectShortcut: false,
                ShowEmptyShortcutsNotice: true,
                ShowPrimaryButton: false,
                PrimaryButtonText: null,
                CanRunShortcut: false,
                RunDisabledReason: "Create a shortcut before running one on these items.",
                SecondaryButtonText: "Close",
                PrimaryAction: PickShortcutDialogPrimaryAction.Close);
        }

        var selectedName = string.IsNullOrWhiteSpace(input.SelectedShortcutName)
            ? null
            : input.SelectedShortcutName.Trim();

        if (selectedName is null)
        {
            return new PickShortcutDialogViewState(
                State: PickShortcutDialogState.NoSelection,
                StatusLine: "Select a shortcut to run on these items. Nothing runs until you choose Run.",
                ItemsSummaryLine: summary,
                ShowItemsSummary: summary is not null,
                ShowShortcutList: true,
                CanSelectShortcut: true,
                ShowEmptyShortcutsNotice: false,
                ShowPrimaryButton: true,
                PrimaryButtonText: "Run",
                CanRunShortcut: false,
                RunDisabledReason: "Select a shortcut first.",
                SecondaryButtonText: "Cancel",
                PrimaryAction: PickShortcutDialogPrimaryAction.None);
        }

        var itemLabel = input.ItemCount == 1 ? "1 item" : $"{input.ItemCount} items";
        return new PickShortcutDialogViewState(
            State: PickShortcutDialogState.Ready,
            StatusLine: $"Ready to run \"{selectedName}\" on {itemLabel}. Nothing runs until you choose Run.",
            ItemsSummaryLine: summary,
            ShowItemsSummary: summary is not null,
            ShowShortcutList: true,
            CanSelectShortcut: true,
            ShowEmptyShortcutsNotice: false,
            ShowPrimaryButton: true,
            PrimaryButtonText: "Run",
            CanRunShortcut: true,
            RunDisabledReason: null,
            SecondaryButtonText: "Cancel",
            PrimaryAction: PickShortcutDialogPrimaryAction.RunShortcut);
    }
}
