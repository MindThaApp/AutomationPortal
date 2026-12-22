using AutomationPortal.App.Logic;
using Xunit;

namespace AutomationPortal.App.Tests;

public class SettingsPageStateModelTests
{
    private static SettingsPageStateInput ReadyInput() => new(
        IsPackaged: true,
        SellsAddOns: true,
        LinksAreOff: false,
        IsOneDriveAvailable: true,
        IsLibraryInOneDrive: false,
        IsLocating: false,
        IsRemovingData: false,
        QuickRunHotkeyProblem: null,
        SelectionHotkeyProblem: null,
        PanelHotkeyProblem: null,
        LocationProblem: null,
        HasCoordinates: false,
        IsSearchActive: false,
        MatchingSectionCount: 10);

    [Theory]
    [InlineData(AutomationPortal.Core.SettingsLoadProblem.NewerVersion, "newer version")]
    [InlineData(AutomationPortal.Core.SettingsLoadProblem.CantRead, "can't be read")]
    [InlineData(AutomationPortal.Core.SettingsLoadProblem.Damaged, "damaged")]
    public void A_settings_file_that_was_not_loaded_shows_its_cause_and_one_copy_details_action(AutomationPortal.Core.SettingsLoadProblem problem, string cause)
    {
        var state = SettingsPageStateModel.Evaluate(ReadyInput() with { LoadProblem = problem });

        Assert.Equal(SettingsPageStatusKind.SettingsFileProblem, state.Kind);
        Assert.True(state.ShowStatusBanner);
        Assert.Contains(cause, state.StatusText);
        Assert.Equal(SettingsPagePrimaryAction.CopyDetails, state.PrimaryAction);
        Assert.False(string.IsNullOrWhiteSpace(state.PrimaryActionLabel));
        Assert.False(string.IsNullOrWhiteSpace(state.PrimaryActionTooltip));
    }

    [Fact]
    public void A_normal_load_shows_no_settings_file_problem()
    {
        var state = SettingsPageStateModel.Evaluate(ReadyInput() with { LoadProblem = AutomationPortal.Core.SettingsLoadProblem.None });
        Assert.Equal(SettingsPageStatusKind.Ready, state.Kind);
        Assert.False(state.ShowStatusBanner);
    }

    [Fact]
    public void Ready_state_enables_all_applicable_controls_and_hides_banner()
    {
        var state = SettingsPageStateModel.Evaluate(ReadyInput());

        Assert.Equal(SettingsPageStatusKind.Ready, state.Kind);
        Assert.False(state.ShowStatusBanner);
        Assert.Equal(SettingsPagePrimaryAction.None, state.PrimaryAction);
        Assert.Null(state.PrimaryActionLabel);
        Assert.True(state.ShowCopilotKeyCard);
        Assert.True(state.ShowPlanHost);
        Assert.True(state.ShowSectionJump);
        Assert.False(state.ShowEmptySearchState);
        Assert.False(state.ShowCoordinatesPanel);
        Assert.True(state.ShowEnterCoordinatesButton);
        Assert.True(state.UseLocationEnabled);
        Assert.Null(state.UseLocationDisabledReason);
        Assert.True(state.MoveToOneDriveEnabled);
        Assert.Null(state.MoveToOneDriveDisabledReason);
        Assert.True(state.LinksModeEnabled);
        Assert.Null(state.LinksModeDisabledReason);
        Assert.False(state.ShowRestoreLinksButton);
        Assert.False(state.RestoreLinksEnabled);
        Assert.True(state.RemoveLinksEnabled);
        Assert.Null(state.RemoveLinksDisabledReason);
        Assert.True(state.RemoveLinksAndDataEnabled);
        Assert.True(state.BackupAndRestoreEnabled);
        Assert.True(state.ChangeLibraryEnabled);
    }

    [Fact]
    public void RemovingData_state_disables_destructive_and_library_controls_with_reason()
    {
        var state = SettingsPageStateModel.Evaluate(ReadyInput() with { IsRemovingData = true });

        Assert.Equal(SettingsPageStatusKind.RemovingData, state.Kind);
        Assert.True(state.ShowStatusBanner);
        Assert.Equal(SettingsPagePrimaryAction.None, state.PrimaryAction);
        Assert.False(state.UseLocationEnabled);
        Assert.False(string.IsNullOrWhiteSpace(state.UseLocationDisabledReason));
        Assert.False(state.MoveToOneDriveEnabled);
        Assert.False(string.IsNullOrWhiteSpace(state.MoveToOneDriveDisabledReason));
        Assert.False(state.LinksModeEnabled);
        Assert.False(string.IsNullOrWhiteSpace(state.LinksModeDisabledReason));
        Assert.False(state.RemoveLinksEnabled);
        Assert.False(state.RemoveLinksAndDataEnabled);
        Assert.False(string.IsNullOrWhiteSpace(state.RemoveLinksAndDataDisabledReason));
        Assert.False(state.BackupAndRestoreEnabled);
        Assert.False(string.IsNullOrWhiteSpace(state.BackupAndRestoreDisabledReason));
        Assert.False(state.ChangeLibraryEnabled);
        Assert.False(string.IsNullOrWhiteSpace(state.ChangeLibraryDisabledReason));
    }

    [Fact]
    public void SearchNoMatches_state_shows_empty_state_with_clear_search_primary_action()
    {
        var state = SettingsPageStateModel.Evaluate(ReadyInput() with
        {
            IsSearchActive = true,
            MatchingSectionCount = 0,
        });

        Assert.Equal(SettingsPageStatusKind.SearchNoMatches, state.Kind);
        Assert.False(state.ShowStatusBanner);
        Assert.True(state.ShowEmptySearchState);
        Assert.False(state.ShowSectionJump);
        Assert.Equal(SettingsPagePrimaryAction.ClearSearch, state.PrimaryAction);
        Assert.False(string.IsNullOrWhiteSpace(state.PrimaryActionLabel));
        Assert.False(string.IsNullOrWhiteSpace(state.PrimaryActionTooltip));
    }

    [Fact]
    public void HotkeyConflict_single_and_multiple_have_distinct_honest_status_and_jump_to_keyboard()
    {
        var single = SettingsPageStateModel.Evaluate(ReadyInput() with
        {
            QuickRunHotkeyProblem = "Already used by another app",
        });
        var multiple = SettingsPageStateModel.Evaluate(ReadyInput() with
        {
            QuickRunHotkeyProblem = "Conflict 1",
            PanelHotkeyProblem = "Conflict 2",
        });

        Assert.Equal(SettingsPageStatusKind.HotkeyConflict, single.Kind);
        Assert.True(single.ShowStatusBanner);
        Assert.Equal(SettingsPagePrimaryAction.JumpToKeyboard, single.PrimaryAction);
        Assert.False(string.IsNullOrWhiteSpace(single.PrimaryActionLabel));
        Assert.False(string.IsNullOrWhiteSpace(single.PrimaryActionTooltip));

        Assert.Equal(SettingsPageStatusKind.HotkeyConflict, multiple.Kind);
        Assert.Contains("2", multiple.StatusText);
        Assert.NotEqual(single.StatusText, multiple.StatusText);
    }

    [Fact]
    public void LinksRemoved_state_shows_restore_primary_action_and_disables_links_mode_and_remove()
    {
        var state = SettingsPageStateModel.Evaluate(ReadyInput() with { LinksAreOff = true });

        Assert.Equal(SettingsPageStatusKind.LinksRemoved, state.Kind);
        Assert.True(state.ShowStatusBanner);
        Assert.Equal(SettingsPagePrimaryAction.RestoreLinks, state.PrimaryAction);
        Assert.False(string.IsNullOrWhiteSpace(state.PrimaryActionLabel));
        Assert.False(string.IsNullOrWhiteSpace(state.PrimaryActionTooltip));
        Assert.True(state.ShowRestoreLinksButton);
        Assert.True(state.RestoreLinksEnabled);
        Assert.False(state.LinksModeEnabled);
        Assert.False(string.IsNullOrWhiteSpace(state.LinksModeDisabledReason));
        Assert.False(state.RemoveLinksEnabled);
        Assert.False(string.IsNullOrWhiteSpace(state.RemoveLinksDisabledReason));
    }

    [Fact]
    public void Locating_state_disables_use_location_button_with_reason()
    {
        var state = SettingsPageStateModel.Evaluate(ReadyInput() with { IsLocating = true });

        Assert.Equal(SettingsPageStatusKind.Locating, state.Kind);
        Assert.True(state.ShowStatusBanner);
        Assert.Equal(SettingsPagePrimaryAction.None, state.PrimaryAction);
        Assert.False(state.UseLocationEnabled);
        Assert.False(string.IsNullOrWhiteSpace(state.UseLocationDisabledReason));
    }

    [Fact]
    public void LocationProblem_state_names_real_cause_and_jumps_to_general()
    {
        const string cause = "Windows location permission is off.";
        var state = SettingsPageStateModel.Evaluate(ReadyInput() with { LocationProblem = cause });

        Assert.Equal(SettingsPageStatusKind.LocationProblem, state.Kind);
        Assert.True(state.ShowStatusBanner);
        Assert.Equal(cause, state.StatusText);
        Assert.Equal(SettingsPagePrimaryAction.JumpToGeneral, state.PrimaryAction);
        Assert.False(string.IsNullOrWhiteSpace(state.PrimaryActionLabel));
        Assert.False(string.IsNullOrWhiteSpace(state.PrimaryActionTooltip));
    }

    [Fact]
    public void OneDrive_disabled_reasons_differ_for_missing_vs_already_inside_OneDrive()
    {
        var missing = SettingsPageStateModel.Evaluate(ReadyInput() with { IsOneDriveAvailable = false });
        var alreadyIn = SettingsPageStateModel.Evaluate(ReadyInput() with { IsOneDriveAvailable = true, IsLibraryInOneDrive = true });

        Assert.False(missing.MoveToOneDriveEnabled);
        Assert.False(string.IsNullOrWhiteSpace(missing.MoveToOneDriveDisabledReason));

        Assert.False(alreadyIn.MoveToOneDriveEnabled);
        Assert.False(string.IsNullOrWhiteSpace(alreadyIn.MoveToOneDriveDisabledReason));

        Assert.NotEqual(missing.MoveToOneDriveDisabledReason, alreadyIn.MoveToOneDriveDisabledReason);
    }

    [Fact]
    public void Unpackaged_and_no_addons_hide_copilot_key_and_plan_host_and_coordinates_toggle()
    {
        var state = SettingsPageStateModel.Evaluate(ReadyInput() with
        {
            IsPackaged = false,
            SellsAddOns = false,
            HasCoordinates = true,
        });

        Assert.False(state.ShowCopilotKeyCard);
        Assert.False(state.ShowPlanHost);
        Assert.True(state.ShowCoordinatesPanel);
        Assert.False(state.ShowEnterCoordinatesButton);
    }

    [Fact]
    public void Every_distinct_status_kind_has_a_distinct_non_empty_status_text()
    {
        var states = new[]
        {
            SettingsPageStateModel.Evaluate(ReadyInput()),
            SettingsPageStateModel.Evaluate(ReadyInput() with { IsRemovingData = true }),
            SettingsPageStateModel.Evaluate(ReadyInput() with { IsSearchActive = true, MatchingSectionCount = 0 }),
            SettingsPageStateModel.Evaluate(ReadyInput() with { QuickRunHotkeyProblem = "Busy" }),
            SettingsPageStateModel.Evaluate(ReadyInput() with { LinksAreOff = true }),
            SettingsPageStateModel.Evaluate(ReadyInput() with { IsLocating = true }),
            SettingsPageStateModel.Evaluate(ReadyInput() with { LocationProblem = "Latitude out of range." }),
            SettingsPageStateModel.Evaluate(ReadyInput() with { LoadProblem = AutomationPortal.Core.SettingsLoadProblem.NewerVersion }),
            SettingsPageStateModel.Evaluate(ReadyInput() with { LoadProblem = AutomationPortal.Core.SettingsLoadProblem.CantRead }),
            SettingsPageStateModel.Evaluate(ReadyInput() with { LoadProblem = AutomationPortal.Core.SettingsLoadProblem.Damaged }),
        };

        Assert.All(states, s => Assert.False(string.IsNullOrWhiteSpace(s.StatusText)));
        Assert.Equal(states.Length, states.Select(s => s.StatusText).Distinct().Count());
    }

    [Fact]
    public void Unreadable_start_shows_crash_reports_off_and_disabled_with_distinct_reasons()
    {
        var ready = SettingsPageStateModel.Evaluate(ReadyInput());
        Assert.True(ready.CrashReportsEnabled);
        Assert.Null(ready.CrashReportsDisabledReason);
        Assert.True(ready.IsCrashReportsChecked(true));
        Assert.False(ready.IsCrashReportsChecked(false));

        var cantRead = SettingsPageStateModel.Evaluate(ReadyInput() with { LoadProblem = AutomationPortal.Core.SettingsLoadProblem.CantRead, CrashReportsBlockedAtStart = true });
        var damaged = SettingsPageStateModel.Evaluate(ReadyInput() with { LoadProblem = AutomationPortal.Core.SettingsLoadProblem.Damaged, CrashReportsBlockedAtStart = true });
        var newer = SettingsPageStateModel.Evaluate(ReadyInput() with { LoadProblem = AutomationPortal.Core.SettingsLoadProblem.NewerVersion, CrashReportsBlockedAtStart = true });
        // Even after TryAgain() clears LoadProblem, CrashReportsBlockedAtStart keeps the switch off with its reason for the session.
        var recoveredMidRun = SettingsPageStateModel.Evaluate(ReadyInput() with { LoadProblem = AutomationPortal.Core.SettingsLoadProblem.None, CrashReportsBlockedAtStart = true });

        var blockedStates = new[] { cantRead, damaged, newer, recoveredMidRun };
        Assert.All(blockedStates, s =>
        {
            Assert.False(s.CrashReportsEnabled);
            Assert.False(s.IsCrashReportsChecked(true));
            Assert.False(string.IsNullOrWhiteSpace(s.CrashReportsDisabledReason));
        });
        Assert.Equal(blockedStates.Length, blockedStates.Select(s => s.CrashReportsDisabledReason).Distinct().Count());
    }

    [Fact]
    public void Unreadable_start_allows_recording_off_for_next_start_until_recorded()
    {
        var canRecordFromNull = SettingsPageStateModel.Evaluate(ReadyInput() with
        {
            LoadProblem = AutomationPortal.Core.SettingsLoadProblem.CantRead,
            CrashReportsBlockedAtStart = true,
            CrashReportsChoice = null,
        });
        Assert.False(canRecordFromNull.CrashReportsEnabled);
        Assert.True(canRecordFromNull.ShowKeepCrashReportsOffButton);
        Assert.Equal(canRecordFromNull.CrashReportsDisabledReason, canRecordFromNull.CrashReportsReasonText);

        var canRecordFromTrue = SettingsPageStateModel.Evaluate(ReadyInput() with
        {
            LoadProblem = AutomationPortal.Core.SettingsLoadProblem.None,
            CrashReportsBlockedAtStart = true,
            CrashReportsChoice = true,
        });
        Assert.True(canRecordFromTrue.ShowKeepCrashReportsOffButton);

        var alreadyOff = SettingsPageStateModel.Evaluate(ReadyInput() with
        {
            LoadProblem = AutomationPortal.Core.SettingsLoadProblem.CantRead,
            CrashReportsBlockedAtStart = true,
            CrashReportsChoice = false,
        });
        Assert.False(alreadyOff.CrashReportsEnabled);
        Assert.False(alreadyOff.ShowKeepCrashReportsOffButton);
        Assert.Contains(Strings.Get("SettingsPage_CrashReports_KeptOffNextStart"), alreadyOff.CrashReportsReasonText);
    }
}
