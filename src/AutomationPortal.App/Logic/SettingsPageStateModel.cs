using AutomationPortal.Core;

namespace AutomationPortal.App.Logic;

public enum SettingsPageStatusKind
{
    Ready,
    SettingsFileProblem,
    RemovingData,
    SearchNoMatches,
    HotkeyConflict,
    LinksRemoved,
    Locating,
    LocationProblem,
}

public enum SettingsPagePrimaryAction
{
    None,
    ClearSearch,
    JumpToKeyboard,
    RestoreLinks,
    JumpToGeneral,
    CopyDetails,
}

public sealed record SettingsPageStateInput(
    bool IsPackaged,
    bool SellsAddOns,
    bool LinksAreOff,
    bool IsOneDriveAvailable,
    bool IsLibraryInOneDrive,
    bool IsLocating,
    bool IsRemovingData,
    string? QuickRunHotkeyProblem,
    string? SelectionHotkeyProblem,
    string? PanelHotkeyProblem,
    string? LocationProblem,
    bool HasCoordinates,
    bool IsSearchActive,
    int MatchingSectionCount,
    SettingsLoadProblem LoadProblem = SettingsLoadProblem.None,
    bool CrashReportsBlockedAtStart = false,
    bool? CrashReportsChoice = null);

public sealed record SettingsPageState(
    SettingsPageStatusKind Kind,
    string StatusText,
    bool ShowStatusBanner,
    SettingsPagePrimaryAction PrimaryAction,
    string? PrimaryActionLabel,
    string? PrimaryActionTooltip,
    bool ShowCopilotKeyCard,
    bool ShowPlanHost,
    bool ShowSectionJump,
    bool ShowEmptySearchState,
    bool ShowCoordinatesPanel,
    bool ShowEnterCoordinatesButton,
    bool UseLocationEnabled,
    string? UseLocationDisabledReason,
    bool MoveToOneDriveEnabled,
    string? MoveToOneDriveDisabledReason,
    bool LinksModeEnabled,
    string? LinksModeDisabledReason,
    bool ShowRestoreLinksButton,
    bool RestoreLinksEnabled,
    bool RemoveLinksEnabled,
    string? RemoveLinksDisabledReason,
    bool RemoveLinksAndDataEnabled,
    string? RemoveLinksAndDataDisabledReason,
    bool BackupAndRestoreEnabled,
    string? BackupAndRestoreDisabledReason,
    bool ChangeLibraryEnabled,
    string? ChangeLibraryDisabledReason,
    bool CrashReportsEnabled = true,
    string? CrashReportsDisabledReason = null,
    bool ShowKeepCrashReportsOffButton = false,
    string? CrashReportsReasonText = null)
{
    public bool IsCrashReportsChecked(bool savedChoice) => CrashReportsEnabled && savedChoice;
}

/// <summary>Explicit state model for SettingsPage: every state has one honest status line, one primary action, and only controls that work in that state.</summary>
public static class SettingsPageStateModel
{
    public static SettingsPageState Evaluate(SettingsPageStateInput input)
    {
        var hotkeyConflictCount =
            (string.IsNullOrWhiteSpace(input.QuickRunHotkeyProblem) ? 0 : 1) +
            (string.IsNullOrWhiteSpace(input.SelectionHotkeyProblem) ? 0 : 1) +
            (string.IsNullOrWhiteSpace(input.PanelHotkeyProblem) ? 0 : 1);

        var hasLocationProblem = !string.IsNullOrWhiteSpace(input.LocationProblem);

        SettingsPageStatusKind kind;
        string statusText;
        SettingsPagePrimaryAction primaryAction;
        string? primaryActionLabel = null;
        string? primaryActionTooltip = null;

        if (input.LoadProblem != SettingsLoadProblem.None)
        {
            // The stored settings were not loaded as written (unreadable, damaged, or saved by a newer version): the file is never overwritten and
            // changes last for this session only. One status line names the cause; the one action copies the technical details.
            kind = SettingsPageStatusKind.SettingsFileProblem;
            statusText = Strings.Get(input.LoadProblem switch
            {
                SettingsLoadProblem.NewerVersion => "SettingsPage_Status_NewerVersion",
                SettingsLoadProblem.Damaged => "SettingsPage_Status_SettingsDamaged",
                _ => "SettingsPage_Status_SettingsUnreadable",
            });
            primaryAction = SettingsPagePrimaryAction.CopyDetails;
            primaryActionLabel = Strings.Get("SettingsPage_CopyDetails");
            primaryActionTooltip = Strings.Get("SettingsPage_CopyDetails_Tip");
        }
        else if (input.IsRemovingData)
        {
            kind = SettingsPageStatusKind.RemovingData;
            statusText = Strings.Get("SettingsPage_Status_RemovingData");
            primaryAction = SettingsPagePrimaryAction.None;
        }
        else if (input.IsSearchActive && input.MatchingSectionCount == 0)
        {
            kind = SettingsPageStatusKind.SearchNoMatches;
            statusText = Strings.Get("SettingsPage_NoSettingsMatch");
            primaryAction = SettingsPagePrimaryAction.ClearSearch;
            primaryActionLabel = Strings.Get("SettingsPage_ClearSearch");
            primaryActionTooltip = Strings.Get("SettingsPage_ClearSearch_Tip");
        }
        else if (hotkeyConflictCount > 0)
        {
            kind = SettingsPageStatusKind.HotkeyConflict;
            statusText = hotkeyConflictCount == 1
                ? Strings.Get("SettingsPage_Status_HotkeyConflictSingle")
                : Strings.Format("SettingsPage_Status_HotkeyConflictMultiple", hotkeyConflictCount);
            primaryAction = SettingsPagePrimaryAction.JumpToKeyboard;
            primaryActionLabel = Strings.Get("SettingsPage_Action_ReviewHotkeys");
            primaryActionTooltip = Strings.Get("SettingsPage_Action_ReviewHotkeys_Tip");
        }
        else if (input.LinksAreOff)
        {
            kind = SettingsPageStatusKind.LinksRemoved;
            statusText = Strings.Get("SettingsPage_Status_LinksRemoved");
            primaryAction = SettingsPagePrimaryAction.RestoreLinks;
            primaryActionLabel = Strings.Get("SettingsPage_RestoreLinks");
            primaryActionTooltip = Strings.Get("SettingsPage_RestoreLinksTip");
        }
        else if (input.IsLocating)
        {
            kind = SettingsPageStatusKind.Locating;
            statusText = Strings.Get("SettingsPage_Status_Locating");
            primaryAction = SettingsPagePrimaryAction.None;
        }
        else if (hasLocationProblem)
        {
            kind = SettingsPageStatusKind.LocationProblem;
            statusText = input.LocationProblem!.Trim();
            primaryAction = SettingsPagePrimaryAction.JumpToGeneral;
            primaryActionLabel = Strings.Get("SettingsPage_Action_ReviewLocation");
            primaryActionTooltip = Strings.Get("SettingsPage_Action_ReviewLocation_Tip");
        }
        else
        {
            kind = SettingsPageStatusKind.Ready;
            statusText = Strings.Get("SettingsPage_Status_Ready");
            primaryAction = SettingsPagePrimaryAction.None;
        }

        var showStatusBanner = kind is not (SettingsPageStatusKind.Ready or SettingsPageStatusKind.SearchNoMatches);

        var removingReason = input.IsRemovingData ? Strings.Get("SettingsPage_Reason_RemovingData") : null;

        var useLocationEnabled = !input.IsLocating && !input.IsRemovingData;
        var useLocationDisabledReason = input.IsRemovingData
            ? removingReason
            : input.IsLocating
                ? Strings.Get("SettingsPage_Reason_Locating")
                : null;

        var moveToOneDriveEnabled = input.IsOneDriveAvailable && !input.IsLibraryInOneDrive && !input.IsRemovingData;
        var moveToOneDriveDisabledReason = input.IsRemovingData
            ? removingReason
            : !input.IsOneDriveAvailable
                ? Strings.Get("SettingsPage_Reason_OneDriveNotFound")
                : input.IsLibraryInOneDrive
                    ? Strings.Get("SettingsPage_Reason_AlreadyInOneDrive")
                    : null;

        var linksModeEnabled = !input.LinksAreOff && !input.IsRemovingData;
        var linksModeDisabledReason = input.IsRemovingData
            ? removingReason
            : input.LinksAreOff
                ? Strings.Get("SettingsPage_Reason_LinksAreOff")
                : null;

        var removeLinksEnabled = !input.LinksAreOff && !input.IsRemovingData;
        var removeLinksDisabledReason = input.IsRemovingData
            ? removingReason
            : input.LinksAreOff
                ? Strings.Get("SettingsPage_Reason_LinksAlreadyOff")
                : null;

        var crashReportsBlocked = input.LoadProblem != SettingsLoadProblem.None || input.CrashReportsBlockedAtStart;
        var crashReportsDisabledReason = !crashReportsBlocked
            ? null
            : Strings.Get(input.LoadProblem switch
            {
                SettingsLoadProblem.NewerVersion => "SettingsPage_CrashReports_Reason_NewerVersion",
                SettingsLoadProblem.Damaged => "SettingsPage_CrashReports_Reason_Damaged",
                SettingsLoadProblem.CantRead => "SettingsPage_CrashReports_Reason_CantRead",
                _ => "SettingsPage_CrashReports_Reason_BlockedAtStart",
            });
        var showKeepCrashReportsOffButton = crashReportsBlocked && input.CrashReportsChoice != false;
        var crashReportsReasonText = !crashReportsBlocked
            ? null
            : input.CrashReportsChoice == false
                ? crashReportsDisabledReason + " " + Strings.Get("SettingsPage_CrashReports_KeptOffNextStart")
                : crashReportsDisabledReason;

        return new SettingsPageState(
            Kind: kind,
            StatusText: statusText,
            ShowStatusBanner: showStatusBanner,
            PrimaryAction: primaryAction,
            PrimaryActionLabel: primaryActionLabel,
            PrimaryActionTooltip: primaryActionTooltip,
            ShowCopilotKeyCard: input.IsPackaged,
            ShowPlanHost: input.SellsAddOns,
            ShowSectionJump: !input.IsSearchActive,
            ShowEmptySearchState: kind == SettingsPageStatusKind.SearchNoMatches,
            ShowCoordinatesPanel: input.HasCoordinates,
            ShowEnterCoordinatesButton: !input.HasCoordinates,
            UseLocationEnabled: useLocationEnabled,
            UseLocationDisabledReason: useLocationDisabledReason,
            MoveToOneDriveEnabled: moveToOneDriveEnabled,
            MoveToOneDriveDisabledReason: moveToOneDriveDisabledReason,
            LinksModeEnabled: linksModeEnabled,
            LinksModeDisabledReason: linksModeDisabledReason,
            ShowRestoreLinksButton: input.LinksAreOff,
            RestoreLinksEnabled: input.LinksAreOff && !input.IsRemovingData,
            RemoveLinksEnabled: removeLinksEnabled,
            RemoveLinksDisabledReason: removeLinksDisabledReason,
            RemoveLinksAndDataEnabled: !input.IsRemovingData,
            RemoveLinksAndDataDisabledReason: removingReason,
            BackupAndRestoreEnabled: !input.IsRemovingData,
            BackupAndRestoreDisabledReason: removingReason,
            ChangeLibraryEnabled: !input.IsRemovingData,
            ChangeLibraryDisabledReason: removingReason,
            CrashReportsEnabled: !crashReportsBlocked,
            CrashReportsDisabledReason: crashReportsDisabledReason,
            ShowKeepCrashReportsOffButton: showKeepCrashReportsOffButton,
            CrashReportsReasonText: crashReportsReasonText);
    }
}
