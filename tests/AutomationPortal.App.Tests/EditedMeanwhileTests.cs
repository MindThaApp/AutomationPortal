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
        Assert.Equal(Paths.LibraryFolder, LibraryRecovery.NewFolder(Paths, chosen: false));
        Assert.EndsWith("Library (2)", LibraryRecovery.NewFolder(Paths.WithLibrary(Path.Combine(_root, "gone")), chosen: true));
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
