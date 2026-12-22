using System.IO;
using AutomationPortal.App.Logic;
using AutomationPortal.App.Pages;
using AutomationPortal.App.Services;
using AutomationPortal.Core;
using AutomationPortal.Core.Testing;
using Xunit;

namespace AutomationPortal.App.Tests;

/// <summary>What the snippet page and the automation sheet do when something else changed or deleted what is open in them, and when the library is missing.</summary>
public sealed class EditedMeanwhileTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "automationportal-tests", "edit-" + Guid.NewGuid().ToString("N")[..8]);
    private AutomationPortalPaths Paths => AutomationPortalPaths.ForRoot(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }
    private JsonShortcutLibrary Library() => new(Paths, null, watch: false);

    // ---- snippets ------------------------------------------------------------------------------

    [Fact]
    public void Typed_snippet_text_is_saved_and_the_other_version_is_shown_and_kept()
    {
        using var lib = Library();
        var s = new Snippet { Abbreviation = ";sig", Text = "first", Folder = "F" };
        lib.SaveSnippet(s);
        var session = new SnippetEditSession(lib.Snippets[0]);
        using (var there = Library()) { var c = there.Snippets[0].Clone(); c.Text = "theirs"; c.Enabled = false; there.SaveSnippet(c); }
        lib.Reload();   // the page waits with its own reload while someone types

        Assert.True(session.Save(lib, session.With(";sig", "mine", true, null)));
        Assert.False(session.Unsaved);
        Assert.Equal(SnippetNoticeKind.OtherKept, session.Notice!.Kind);
        Assert.Equal("theirs", session.Notice.OtherText);
        var copy = Assert.Single(Directory.GetFiles(Paths.LibraryFolder, "snippets.json.replaced-*"));
        Assert.Contains(Path.GetFileName(copy), session.Notice.Text);
        Assert.Contains("theirs", File.ReadAllText(copy));
        Assert.Equal("mine", lib.Snippets[0].Text);

        // Typing goes on: the note stays until it is closed, and no further copies are made.
        Assert.True(session.Save(lib, session.With(";sig", "mine more", true, null)));
        Assert.Equal(SnippetNoticeKind.OtherKept, session.Notice.Kind);
        session.CloseNotice();
        Assert.Null(session.Notice);
        Assert.Single(Directory.GetFiles(Paths.LibraryFolder, "snippets.json.replaced-*"));
    }

    [Fact]
    public void Typed_snippet_text_that_cant_be_saved_stays_with_the_reason_and_is_saved_later()
    {
        using var lib = Library();
        lib.SaveSnippet(new Snippet { Abbreviation = ";a", Text = "first" });
        var session = new SnippetEditSession(lib.Snippets[0]);
        var file = Path.Combine(Paths.LibraryFolder, "snippets.json");
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.False(session.Save(lib, session.With(";a", "typed", false, null)));
            Assert.True(session.Unsaved);
            Assert.Equal(SnippetNoticeKind.NotSaved, session.Notice!.Kind);
            Assert.True(session.Notice.ShowDiscard);
            session.CloseNotice();
            Assert.NotNull(session.Notice);   // only saving or discarding ends it
        }
        Assert.True(session.Save(lib, session.With(";a", "typed", false, null)));
        Assert.Null(session.Notice);
        Assert.Equal("typed", lib.Snippets[0].Text);
    }

    [Fact]
    public void Snippet_deleted_elsewhere_comes_back_only_when_the_person_adds_it_again()
    {
        using var lib = Library();
        lib.SaveSnippet(new Snippet { Abbreviation = ";a", Text = "first" });
        var id = lib.Snippets[0].Id;
        var session = new SnippetEditSession(lib.Snippets[0]);
        using (var there = Library()) there.DeleteSnippet(id);
        for (var i = 0; i < 3; i++) Assert.False(session.Save(lib, session.With(";a", "typed", false, null)));
        Assert.Empty(lib.Snippets);
        Assert.Equal(SnippetNoticeKind.Deleted, session.Notice!.Kind);
        Assert.True(session.AddAgain(lib, session.With(";a", "typed", false, null)));
        Assert.False(session.Unsaved);
        Assert.Equal("typed", Assert.Single(lib.Snippets).Text);
        Assert.Equal(session.Id, lib.Snippets[0].Id);
        Assert.NotEqual(id, session.Id);
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(3, "the reason")]
    [InlineData(3, null)]
    public void Unsaved_snippet_text_stays_in_reach_in_every_state_of_the_page(int total, string? readOnly)
    {
        var m = SnippetsPageStateModel.Evaluate(new SnippetsPageInput(total, total, total, false, HasSelection: false, ReadOnlyReason: readOnly, HasUnsavedText: true));
        Assert.True(m.ShowMainGrid);
        Assert.False(m.ShowEmptyState);
        Assert.True(m.EditorEnabled);
        Assert.Equal(readOnly is null, m.CanChange);
    }

    // ---- automations ----------------------------------------------------------------------------

    private static Automation Daily(Guid shortcut) => new() { ShortcutId = shortcut, Trigger = new TriggerInstance { TriggerId = "time.daily" }, CreatedAt = default };

    [Fact]
    public void Automation_changed_elsewhere_is_shown_before_it_is_replaced_and_then_kept()
    {
        using var lib = Library();
        var target = Guid.NewGuid();
        lib.SaveAutomation(Daily(target));
        var opened = lib.Automations[0].Clone();
        var state = AutomationWizardState.FromAutomation(opened);
        state.NotifyWhenRun = true;
        using (var there = Library()) { var c = there.Automations[0].Clone(); c.CooldownSeconds = 600; there.SaveAutomation(c); }

        var first = AutomationEdit.Save(lib, state, target, opened, overOther: false);
        Assert.Equal(AutomationEditOutcome.ChangedElsewhere, first.Outcome);
        Assert.Equal(600, first.Other!.CooldownSeconds);
        Assert.Equal(600, lib.Automations[0].CooldownSeconds);   // nothing written
        Assert.True(state.NotifyWhenRun);   // and the sheet still has the person's edit

        var second = AutomationEdit.Save(lib, state, target, opened, overOther: true);
        Assert.Equal(AutomationEditOutcome.Saved, second.Outcome);
        Assert.Contains("600", File.ReadAllText(Path.Combine(Paths.LibraryFolder, second.CopyName!)));
        Assert.True(lib.Automations[0].NotifyWhenRun);
        Assert.Equal(0, lib.Automations[0].CooldownSeconds);
    }

    [Fact]
    public void Pause_and_last_run_that_came_while_the_sheet_was_open_are_kept_without_a_question()
    {
        using var lib = Library();
        var target = Guid.NewGuid();
        lib.SaveAutomation(Daily(target));
        var opened = lib.Automations[0].Clone();
        var state = AutomationWizardState.FromAutomation(opened);
        state.NotifyWhenRun = true;
        var ran = new DateTimeOffset(2026, 12, 22, 1, 2, 3, TimeSpan.Zero);
        foreach (var elsewhere in new[] { false, true })   // by this app, then by another PC that this library hasn't read yet
        {
            using var other = elsewhere ? Library() : null;
            var from = other ?? lib;
            var c = from.Automations[0].Clone(); c.Enabled = false; c.PausedReason = "ran too often"; c.LastRun = ran = ran.AddDays(1);
            from.SaveAutomation(c);
            var result = AutomationEdit.Save(lib, state, target, opened, overOther: false);
            Assert.Equal(AutomationEditOutcome.Saved, result.Outcome);
            Assert.Null(result.CopyName);
            var saved = Assert.Single(lib.Automations);
            Assert.False(saved.Enabled);
            Assert.Equal("ran too often", saved.PausedReason);
            Assert.Equal(ran, saved.LastRun);
            Assert.True(saved.NotifyWhenRun);
            opened = saved.Clone();
        }
        Assert.Empty(Directory.GetFiles(Paths.LibraryFolder, "automations.json.replaced-*"));
    }

    [Fact]
    public void Save_mine_does_not_switch_an_automation_back_on_that_was_just_switched_off()
    {
        using var lib = Library();
        var target = Guid.NewGuid();
        lib.SaveAutomation(Daily(target));
        var opened = lib.Automations[0].Clone();
        var state = AutomationWizardState.FromAutomation(opened);
        state.NotifyWhenRun = true;
        void There(Action<Automation> change) { using var there = Library(); var c = there.Automations[0].Clone(); change(c); there.SaveAutomation(c); }
        There(c => c.CooldownSeconds = 600);
        Assert.Equal(AutomationEditOutcome.ChangedElsewhere, AutomationEdit.Save(lib, state, target, opened, overOther: false).Outcome);
        There(c => { c.Enabled = false; c.PausedReason = "ran too often"; });   // while the person looks at both versions
        var saved = AutomationEdit.Save(lib, state, target, opened, overOther: true);
        Assert.Equal(AutomationEditOutcome.Saved, saved.Outcome);
        Assert.NotNull(saved.CopyName);
        var now = Assert.Single(lib.Automations);
        Assert.False(now.Enabled);
        Assert.Equal("ran too often", now.PausedReason);
        Assert.True(now.NotifyWhenRun);
    }

    [Fact]
    public void Typing_in_a_snippet_does_not_switch_it_back_on()
    {
        using var lib = Library();
        lib.SaveSnippet(new Snippet { Abbreviation = ";a", Text = "first" });
        var session = new SnippetEditSession(lib.Snippets[0]);
        using (var there = Library()) { var c = there.Snippets[0].Clone(); c.Enabled = false; there.SaveSnippet(c); }
        Assert.True(session.Save(lib, session.With(";a", "typed", false, null)));
        Assert.True(session.Save(lib, session.With(";a", "typed more", false, null)));
        Assert.False(lib.Snippets[0].Enabled);
        Assert.Equal("typed more", lib.Snippets[0].Text);
        Assert.Single(Directory.GetFiles(Paths.LibraryFolder, "snippets.json.replaced-*"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Automation_deleted_while_the_sheet_was_open_is_not_brought_back(bool elsewhere)
    {
        using var lib = Library();
        lib.SaveAutomation(Daily(Guid.NewGuid()));
        var opened = lib.Automations[0].Clone();
        if (elsewhere) { using var there = Library(); there.DeleteAutomation(opened.Id); } else lib.DeleteAutomation(opened.Id);
        foreach (var over in new[] { false, true })
            Assert.Equal(AutomationEditOutcome.DeletedElsewhere, AutomationEdit.Save(lib, AutomationWizardState.FromAutomation(opened), opened.ShortcutId, opened, over).Outcome);
        Assert.Empty(lib.Automations);
    }

    // ---- the library is missing --------------------------------------------------------------------

    private static LibraryPageInput Page(int total, int shown, bool missing, string? why, string? query = null) =>
        new(AppPage.Library, query, total, shown, shown, 0, CanAddMoreShortcuts: true, ShortcutCap: null, RecentlyDeletedCount: 2, HideStartHere: false, LibraryMissing: missing, ReadOnlyReason: why);

    [Theory]
    [InlineData(null)]
    [InlineData("backup")]
    public void Missing_library_is_said_and_only_the_ways_out_are_offered(string? query)
    {
        var m = LibraryPageStateModel.Evaluate(Page(0, 0, missing: true, "the reason", query));
        Assert.Equal(LibraryPageState.LibraryMissing, m.State);
        Assert.Equal(LibraryPrimaryAction.LookAgain, m.PrimaryAction);
        Assert.True(m.ShowEmptyState);
        Assert.False(m.CanCreateShortcut);
        Assert.Equal("the reason", m.CreateDisabledTooltip);
        Assert.False(m.ShowTileList || m.ShowNewShortcutTile || m.ShowStartHere || m.ShowUpgradeButton || m.ShowRecentlyDeleted || m.ShowClearSearch);
        Assert.False(string.IsNullOrWhiteSpace(m.StatusLine));
    }

    [Theory]
    [InlineData(LibraryFolderState.NotFound, SettingsLoadProblem.None, true, true, false, true, true)]
    [InlineData(LibraryFolderState.NotInFolder, SettingsLoadProblem.None, false, true, false, true, true)]
    [InlineData(LibraryFolderState.SettingsUnreadable, SettingsLoadProblem.CantRead, true, true, false, false, false)]
    [InlineData(LibraryFolderState.SettingsUnreadable, SettingsLoadProblem.NewerVersion, true, false, false, false, false)]
    [InlineData(LibraryFolderState.SettingsUnreadable, SettingsLoadProblem.Damaged, true, false, true, true, true)]
    [InlineData(LibraryFolderState.SettingsUnreadable, SettingsLoadProblem.Damaged, false, false, false, true, true)]
    public void Each_missing_state_names_its_cause_and_offers_only_what_can_help(LibraryFolderState state, SettingsLoadProblem settings, bool holds, bool retry, bool use, bool choose, bool start)
    {
        var m = LibraryPageStateModel.Evaluate(Page(0, 0, missing: true, "the reason") with { FolderState = state, SettingsProblem = settings, LibraryFolder = "X:\\Lib", FolderHoldsLibrary = holds });
        Assert.Equal((retry, use, choose, start), (m.Missing!.ShowRetry, m.Missing.ShowUseThis, m.Missing.ShowChoose, m.Missing.ShowNew));
        Assert.Equal(settings == SettingsLoadProblem.NewerVersion ? LibraryPrimaryAction.UpdateApp : retry ? LibraryPrimaryAction.LookAgain : use ? LibraryPrimaryAction.UseThisLibrary : LibraryPrimaryAction.ChooseFolder, m.PrimaryAction);
        Assert.Equal(state != LibraryFolderState.NotFound, m.Missing.Text.Contains("the reason"));
        // A folder that is only a guess is shown when it is offered, and never as the place that was looked in.
        Assert.Equal(use || state != LibraryFolderState.SettingsUnreadable, m.Missing.Text.Contains("X:\\Lib"));
        Assert.Equal(m.Missing.Title, m.StatusLine);
        Assert.False(m.CanCreateShortcut);
    }

    [Theory]
    [InlineData(SettingsLoadProblem.CantRead, false, false, true, false)]
    [InlineData(SettingsLoadProblem.CantRead, true, false, true, true)]
    [InlineData(SettingsLoadProblem.NewerVersion, false, true, false, true)]
    [InlineData(SettingsLoadProblem.Damaged, true, false, false, false)]
    public void Settings_that_stay_unreadable_leave_a_way_on(SettingsLoadProblem problem, bool stuck, bool update, bool retry, bool open)
    {
        var m = LibraryPageStateModel.Evaluate(Page(0, 0, missing: true, "the reason") with { FolderState = LibraryFolderState.SettingsUnreadable, SettingsProblem = problem, SettingsStuck = stuck });
        Assert.Equal((update, retry, open), (m.Missing!.ShowUpdate, m.Missing.ShowRetry, m.Missing.ShowOpenSettings));
        Assert.Equal(open, m.Missing.Text.Contains("settings.json"));
        if (update) Assert.Equal(LibraryPrimaryAction.UpdateApp, m.PrimaryAction);
    }

    [Fact]
    public void Folder_with_only_lists_is_offered_and_never_the_first_choice()
    {
        var m = LibraryPageStateModel.Evaluate(Page(0, 0, missing: true, "the reason") with { FolderState = LibraryFolderState.NotInFolder, FolderHoldsOnlyLists = true });
        Assert.True(m.Missing!.ShowUseAnyway);
        Assert.Equal(LibraryPrimaryAction.LookAgain, m.PrimaryAction);
        Assert.False(LibraryPageStateModel.Evaluate(Page(0, 0, missing: true, "the reason") with { FolderState = LibraryFolderState.NotInFolder }).Missing!.ShowUseAnyway);
    }

    [Fact]
    public void Settings_that_can_be_read_again_open_the_library_they_name()
    {
        var none = Array.Empty<string>();
        var here = Paths.ForSettings(new AppSettings { LibraryUnknown = SettingsLoadProblem.CantRead }, true);
        Assert.Equal(LibraryStart.Next.UseLibrary, LibraryStart.After(here, Paths.WithLibrary(here.LibraryFolder + "\\"), false, none));
        Assert.Equal(LibraryStart.Next.Restart, LibraryStart.After(here, Paths.WithLibrary(Path.Combine(_root, "elsewhere")), false, none));
        Assert.Equal(LibraryStart.Next.Restart, LibraryStart.After(here, Paths.ForSettings(new AppSettings { LibraryUnknown = SettingsLoadProblem.Damaged }, true), false, none));
        // The same problem as now: a restart would change nothing, whoever asks.
        foreach (var byPerson in new[] { false, true }) Assert.Equal(LibraryStart.Next.Wait, LibraryStart.After(here, here, byPerson, none));
    }

    [Theory]
    [InlineData("moved")]
    [InlineData("damaged")]
    public void Settings_that_are_locked_at_every_start_restart_the_app_only_once(string what)
    {
        Directory.CreateDirectory(Paths.RoamingRoot);
        File.WriteAllText(Paths.SettingsFile, what == "damaged" ? "{ oops" : "{ \"settingsVersion\": 1, \"libraryFolder\": \"" + Path.Combine(_root, "moved").Replace("\\", "\\\\") + "\" }");
        IReadOnlyList<string> args = new[] { "--background" };
        var restarts = 0;
        for (var start = 0; start < 5; start++)
        {
            JsonSettingsStore store;
            AutomationPortalPaths inUse;
            using (new FileStream(Paths.SettingsFile, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                store = new JsonSettingsStore(Paths);
                inUse = Paths.ForSettings(store.Current, true);
                store.TryAgain();
                Assert.Equal(LibraryStart.Next.Wait, LibraryStart.After(inUse, Paths.ForSettings(store.Current, true), false, args));
            }
            store.TryAgain();   // five seconds later it is free
            var wanted = Paths.ForSettings(store.Current, true);
            var next = LibraryStart.After(inUse, wanted, false, args);
            Assert.Equal(LibraryStart.Next.Restart, LibraryStart.After(inUse, wanted, byPerson: true, args));   // the person can always ask for it
            if (next == LibraryStart.Next.Restart) { restarts++; args = LibraryStart.RestartArgs(args, automatic: true); }
        }
        Assert.Equal(1, restarts);
        Assert.Equal(new[] { "--background", LibraryStart.RestartedSwitch }, args);
        Assert.Contains(LibraryStart.RestartedSwitch, LibraryStart.RestartArgs(args, automatic: false));   // still the same chain
    }

    [Fact]
    public void Library_that_went_away_while_running_keeps_showing_its_shortcuts()
    {
        var m = LibraryPageStateModel.Evaluate(Page(5, 5, missing: true, "the reason"));
        Assert.Equal(LibraryPageState.CantSave, m.State);
        Assert.Equal("the reason", m.StatusLine);
        Assert.True(m.ShowTileList);
        Assert.False(m.CanCreateShortcut);
        Assert.False(m.ShowNewShortcutTile);
        Assert.Equal(LibraryPrimaryAction.None, m.PrimaryAction);
    }

    [Fact]
    public void Only_a_folder_with_a_library_can_take_its_place_and_a_new_one_goes_to_an_empty_folder()
    {
        Directory.CreateDirectory(_root);
        Assert.False(LibraryRecovery.HoldsLibrary(_root));
        using (var old = Library()) old.Save(new Shortcut { Name = "Old" });
        Assert.True(LibraryRecovery.HoldsLibrary(Paths.LibraryFolder));
        Assert.Equal(AutomationPortalPaths.ForRoot(Path.Combine(_root, "fresh")).LibraryFolder, LibraryRecovery.NewFolder(AutomationPortalPaths.ForRoot(Path.Combine(_root, "fresh"))));
        Assert.EndsWith("Library (2)", LibraryRecovery.NewFolder(Paths.WithLibrary(Path.Combine(_root, "gone"))));
    }

    [Fact]
    public void Last_good_keys_are_offered_only_when_they_can_help()
    {
        Assert.True(AiSettingsState.EvaluateKeys("why", canStartAgain: true, hasLastGood: true)!.ShowLastGood);
        Assert.False(AiSettingsState.EvaluateKeys("why", canStartAgain: true)!.ShowLastGood);
        Assert.False(AiSettingsState.EvaluateKeys("why", canStartAgain: false, hasLastGood: true)!.ShowLastGood);
        Assert.Null(AiSettingsState.EvaluateKeys(null, canStartAgain: true, hasLastGood: true));
    }
}
