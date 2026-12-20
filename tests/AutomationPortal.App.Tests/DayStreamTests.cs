using AutomationPortal.Actions.Documents;
using AutomationPortal.App.Logic;
using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.App.Tests;

public class DayStreamStateModelTests
{
    private static readonly DateTime Now = new(2026, 12, 16, 14, 6, 0);

    private static DayStreamInput Input(bool loading = false, string? error = null, int dayOffset = 0, int ran = 0, int upcoming = 0, int events = 0,
        bool anyEver = true, bool paused = false, bool narrow = false, bool overlay = false) =>
        new(loading, error, Now.Date.AddDays(dayOffset), Now, ran, upcoming, events, events, anyEver, paused, paused ? "Paused until 15:00" : null, narrow, overlay);

    [Theory]
    [InlineData(true, null, 0, 0, true, DayStreamState.Loading, DayStreamAction.None)]
    [InlineData(false, "disk said no", 0, 0, true, DayStreamState.HistoryUnavailable, DayStreamAction.Retry)]
    [InlineData(false, null, 0, 0, false, DayStreamState.NoRunsYet, DayStreamAction.NewAutomation)]
    [InlineData(false, null, 0, 0, true, DayStreamState.NothingScheduled, DayStreamAction.NewAutomation)]
    [InlineData(false, null, 3, 0, true, DayStreamState.RunsOnly, DayStreamAction.AllHistory)]
    [InlineData(false, null, 0, 2, true, DayStreamState.UpcomingOnly, DayStreamAction.Automations)]
    [InlineData(false, null, 3, 2, true, DayStreamState.Both, DayStreamAction.AllHistory)]
    public void Each_state_has_one_primary_action_that_moves_it_on(bool loading, string? error, int ran, int upcoming, bool anyEver, DayStreamState state, DayStreamAction action)
    {
        var m = DayStreamStateModel.Evaluate(Input(loading, error, ran: ran, upcoming: upcoming, anyEver: anyEver));
        Assert.Equal(state, m.State);
        Assert.Equal(action, m.Primary);
        Assert.False(string.IsNullOrWhiteSpace(m.StatusLine));
        Assert.DoesNotContain("DayStream_", m.StatusLine);
        if (action != DayStreamAction.None) Assert.DoesNotContain("DayStream_", m.PrimaryLabel + m.PrimaryTip);
    }

    [Fact]
    public void Every_cause_has_its_own_status_line()
    {
        var lines = new[]
        {
            Input(loading: true), Input(loading: true, dayOffset: -1), Input(error: "x"), Input(anyEver: false), Input(), Input(dayOffset: -2), Input(dayOffset: 2),
            Input(ran: 3), Input(ran: 3, dayOffset: -1), Input(upcoming: 2), Input(upcoming: 2, dayOffset: 1), Input(ran: 3, upcoming: 2), Input(upcoming: 2, paused: true),
        }.Select(i => DayStreamStateModel.Evaluate(i).StatusLine).ToList();
        Assert.Equal(lines.Count, lines.Distinct().Count());
    }

    [Fact]
    public void Loading_shows_no_list_no_empty_state_and_no_action()
    {
        var m = DayStreamStateModel.Evaluate(Input(loading: true, ran: 3, upcoming: 2));
        Assert.False(m.ShowList);
        Assert.False(m.ShowEmpty);
        Assert.False(m.ShowNowLine);
        Assert.False(m.ShowErrorDetails);
        Assert.Equal(DayStreamAction.None, m.Primary);
    }

    [Fact]
    public void An_empty_today_shows_the_sunrise_title_and_the_events_still_show()
    {
        var m = DayStreamStateModel.Evaluate(Input(events: 2));
        Assert.True(m.ShowEmpty);
        Assert.False(m.ShowList);
        Assert.True(m.ShowEvents);
        Assert.Equal(Strings.Get("DayStream_Empty_Today"), m.EmptyTitle);
    }

    [Fact]
    public void History_that_cannot_be_read_shows_its_details_keeps_what_is_still_to_come_and_offers_a_retry()
    {
        var m = DayStreamStateModel.Evaluate(Input(error: "denied", upcoming: 2));
        Assert.Equal(DayStreamState.HistoryUnavailable, m.State);
        Assert.True(m.ShowErrorDetails);
        Assert.True(m.ShowList);
        Assert.False(m.ShowEmpty);
        var empty = DayStreamStateModel.Evaluate(Input(error: "denied"));
        Assert.False(empty.ShowEmpty);   // the error is the reason, not "nothing scheduled"
        Assert.False(empty.ShowList);
    }

    [Fact]
    public void A_pause_names_itself_and_offers_resume_only_while_something_is_still_to_come()
    {
        var m = DayStreamStateModel.Evaluate(Input(ran: 1, upcoming: 2, paused: true));
        Assert.Equal(DayStreamAction.Resume, m.Primary);
        Assert.Contains("Paused until 15:00", m.StatusLine);
        var past = DayStreamStateModel.Evaluate(Input(ran: 1, paused: true, dayOffset: -1));
        Assert.NotEqual(DayStreamAction.Resume, past.Primary);
        var nothing = DayStreamStateModel.Evaluate(Input(paused: true));
        Assert.NotEqual(DayStreamAction.Resume, nothing.Primary);
    }

    [Fact]
    public void The_now_line_and_events_show_only_on_today()
    {
        Assert.True(DayStreamStateModel.Evaluate(Input(ran: 1, upcoming: 1, events: 1)).ShowNowLine);
        var yesterday = DayStreamStateModel.Evaluate(Input(ran: 1, dayOffset: -1, events: 1));
        Assert.False(yesterday.ShowNowLine);
        Assert.False(yesterday.ShowEvents);
        Assert.Equal(Strings.Get("DayStream_Yesterday"), yesterday.DayTitle);
        Assert.Equal(Strings.Get("DayStream_Tomorrow"), DayStreamStateModel.Evaluate(Input(dayOffset: 1)).DayTitle);
        Assert.Equal(Strings.Get("DayStream_Today"), DayStreamStateModel.Evaluate(Input()).DayTitle);
    }

    [Fact]
    public void A_past_empty_day_points_at_all_history_not_at_a_new_automation()
    {
        var m = DayStreamStateModel.Evaluate(Input(dayOffset: -3));
        Assert.Equal(DayStreamState.NothingScheduled, m.State);
        Assert.Equal(DayStreamAction.AllHistory, m.Primary);
        // A past day is never "nothing has run yet", even on a fresh install.
        Assert.Equal(DayStreamState.NothingScheduled, DayStreamStateModel.Evaluate(Input(dayOffset: -1, anyEver: false)).State);
    }

    [Fact]
    public void The_day_arrows_stop_at_seven_days_and_say_why()
    {
        var oldest = DayStreamStateModel.Evaluate(Input(dayOffset: -DayStreamStateModel.MaxDaysBack));
        Assert.False(oldest.CanGoBack);
        Assert.True(oldest.CanGoForward);
        Assert.Equal(Strings.Get("DayStream_BackLimit_Tip"), oldest.BackTip);
        var furthest = DayStreamStateModel.Evaluate(Input(dayOffset: DayStreamStateModel.MaxDaysAhead));
        Assert.False(furthest.CanGoForward);
        Assert.Equal(Strings.Get("DayStream_ForwardLimit_Tip"), furthest.ForwardTip);
        var today = DayStreamStateModel.Evaluate(Input());
        Assert.True(today.CanGoBack && today.CanGoForward);
    }

    [Fact]
    public void A_narrow_window_folds_the_stream_into_a_rail_that_opens_it_and_keeps_the_honest_line()
    {
        var wide = DayStreamStateModel.Evaluate(Input(ran: 2, upcoming: 1));
        var rail = DayStreamStateModel.Evaluate(Input(ran: 2, upcoming: 1, narrow: true));
        Assert.Equal(DayStreamState.NarrowRail, rail.State);
        Assert.Equal(DayStreamAction.OpenStream, rail.Primary);
        Assert.True(rail.ShowRail);
        Assert.False(rail.ShowList || rail.ShowEmpty || rail.ShowEvents || rail.CanGoBack || rail.CanGoForward || rail.ShowClose);
        Assert.Equal(wide.StatusLine, rail.StatusLine);

        var overlay = DayStreamStateModel.Evaluate(Input(ran: 2, upcoming: 1, narrow: true, overlay: true));
        Assert.Equal(DayStreamState.Both, overlay.State);
        Assert.True(overlay.ShowClose);
        Assert.False(overlay.ShowRail);
        Assert.False(wide.ShowClose);
    }
}

public class DayStreamItemsTests
{
    private static readonly DateTime Now = new(2026, 12, 16, 14, 6, 0);   // a Wednesday

    private static Dictionary<string, ParamValue> Daily(string time, params string[] days)
    {
        var d = new Dictionary<string, ParamValue> { ["time"] = ParamValue.Time(time) };
        if (days.Length > 0) d["days"] = ParamValue.List(days);
        return d;
    }

    private static Automation Auto(string time, bool enabled = true, RunMode mode = RunMode.Immediately, params string[] days) => new()
    {
        Id = Guid.NewGuid(), ShortcutId = Guid.NewGuid(), Enabled = enabled, RunMode = mode,
        Trigger = new TriggerInstance { TriggerId = "time.daily", Parameters = Daily(time, days) },
    };

    [Fact]
    public void Time_triggers_are_the_timeline_and_everything_else_is_an_event()
    {
        Assert.True(DayStreamItems.IsSchedule("time.daily"));
        Assert.True(DayStreamItems.IsSchedule("time.interval"));
        Assert.False(DayStreamItems.IsSchedule("app.opened"));
        Assert.False(DayStreamItems.IsSchedule("usb.connected"));
    }

    [Fact]
    public void The_next_run_on_a_day_comes_from_the_scheduler_and_skips_times_already_gone()
    {
        Assert.Equal(Now.Date.AddHours(17.5), DayStreamItems.NextOn("time.daily", Daily("17:30"), Now.Date, Now));
        Assert.Null(DayStreamItems.NextOn("time.daily", Daily("08:00"), Now.Date, Now));                 // already past today
        Assert.Equal(Now.Date.AddDays(1).AddHours(8), DayStreamItems.NextOn("time.daily", Daily("08:00"), Now.Date.AddDays(1), Now));
        Assert.Null(DayStreamItems.NextOn("time.daily", Daily("17:30", "sat", "sun"), Now.Date, Now));  // not on a Wednesday
        Assert.Null(DayStreamItems.NextOn("time.daily", Daily("17:30"), Now.Date.AddDays(-1), Now));     // a past day has nothing to come
        Assert.Null(DayStreamItems.NextOn("app.opened", new Dictionary<string, ParamValue>(), Now.Date, Now));
    }

    [Fact]
    public void A_schedule_at_midnight_counts_on_a_later_day()
    {
        Assert.Equal(Now.Date.AddDays(2), DayStreamItems.NextOn("time.daily", Daily("00:00"), Now.Date.AddDays(2), Now));
    }

    [Fact]
    public void Upcoming_rows_are_the_automations_that_are_on_soonest_first_with_ask_first_marked()
    {
        var late = Auto("21:00");
        var soon = Auto("17:30", mode: RunMode.AskFirst);
        var off = Auto("16:00", enabled: false);
        var gone = Auto("09:00");
        var rows = DayStreamItems.Upcoming(new[] { late, soon, off, gone }.Select(a => (a, "n", "w", (ShortcutFamily?)null)), Now.Date, Now);
        Assert.Equal(new[] { soon.Id, late.Id }, rows.Select(r => r.AutomationId));
        Assert.True(rows[0].AsksFirst);
        Assert.False(rows[1].AsksFirst);
    }

    [Fact]
    public void The_when_sentence_reads_schedule_then_ask_first_then_conditions()
    {
        Assert.Equal("At 17:30 on weekdays", DayStreamItems.WhenSentence("At 17:30 on weekdays", false, ""));
        Assert.Equal("At 17:30 on weekdays · " + Strings.Get("DayStream_AskMeFirst"), DayStreamItems.WhenSentence("At 17:30 on weekdays", true, ""));
        Assert.Equal("Every day at 9:00 · " + Strings.Get("DayStream_AskMeFirst") + " · Only if on battery",
            DayStreamItems.WhenSentence("Every day at 9:00", true, "Only if on battery"));
    }

    [Fact]
    public void Runs_on_a_day_are_that_days_runs_oldest_first()
    {
        var day = Now.Date;
        RunRecord R(string id, DateTime at) => new() { RunId = id, Started = new DateTimeOffset(at) };
        var runs = new[] { R("b", day.AddHours(13)), R("y", day.AddHours(-1)), R("a", day.AddHours(9)), R("t", day.AddDays(1).AddHours(1)) };
        Assert.Equal(new[] { "a", "b" }, DayStreamItems.RunsOn(runs, day).Select(r => r.RunId));
    }

    [Theory]
    [InlineData(RunStatus.Succeeded, StreamOutcome.Ran)]
    [InlineData(RunStatus.Failed, StreamOutcome.DidntFinish)]
    [InlineData(RunStatus.Cancelled, StreamOutcome.YouStopped)]
    [InlineData(RunStatus.Stopped, StreamOutcome.StoppedItself)]
    public void Each_ending_has_its_own_words(RunStatus status, StreamOutcome outcome)
    {
        Assert.Equal(outcome, DayStreamItems.OutcomeOf(status));
        Assert.DoesNotContain("DayStream_", Strings.Get(DayStreamItems.OutcomeKey(outcome)));
    }

    [Fact]
    public void A_run_that_moved_files_says_so_and_offers_the_existing_undo()
    {
        var journal = new JournaledRun
        {
            RunId = "r1",
            Changes = new[]
            {
                new FileChange { Kind = FileChangeKind.Moved, From = @"C:\in\a.txt", Path = @"C:\out\a.txt" },
                new FileChange { Kind = FileChangeKind.Moved, From = @"C:\in\b.txt", Path = @"C:\out\b.txt" },
            },
        };
        var bar = RunResultText.ForRun("Tidy Downloads", "r1", journal, _ => true);
        var run = new RunRecord { RunId = "r1", ShortcutName = "Tidy Downloads", Status = RunStatus.Succeeded, Started = DateTimeOffset.Now, OutputPreview = "ignored" };
        var item = DayStreamItems.Past(run, bar, ShortcutFamily.Files);
        Assert.Equal(bar!.Summary, item.What);
        Assert.True(item.CanUndo);
        Assert.Equal(StreamOutcome.Ran, item.Outcome);
        Assert.Equal(ShortcutFamily.Files, item.Family);
    }

    [Fact]
    public void A_run_that_did_not_finish_shows_the_first_line_of_its_problem_and_no_undo()
    {
        var run = new RunRecord { RunId = "r2", ShortcutName = "Backup", Status = RunStatus.Failed, Started = DateTimeOffset.Now, ErrorMessage = "The folder is missing.\nstack trace here" };
        var item = DayStreamItems.Past(run, null, null);
        Assert.Equal(StreamOutcome.DidntFinish, item.Outcome);
        Assert.Equal("The folder is missing.", item.What);
        Assert.False(item.CanUndo);
        Assert.Null(item.Note);
    }

    [Fact]
    public void A_plain_run_shows_the_first_line_of_its_result_trimmed()
    {
        var run = new RunRecord { RunId = "r3", Status = RunStatus.Succeeded, Started = DateTimeOffset.Now, OutputPreview = new string('x', 300) + "\nmore" };
        var item = DayStreamItems.Past(run, null, null);
        Assert.Equal(120, item.What.Length);
        Assert.EndsWith("…", item.What);
        Assert.Equal("", DayStreamItems.FirstLine(null));
    }
}

public class PastRowWhatTests
{
    private static RunRecord Run(string output, params (string Title, string? Error)[] steps)
    {
        var r = new RunRecord { RunId = "r", ShortcutName = "Morning", Status = RunStatus.Succeeded, Started = DateTimeOffset.Now, OutputPreview = output };
        foreach (var (t, e) in steps) r.Steps.Add(new StepLog { Title = t, Error = e });
        return r;
    }

    [Theory]
    [InlineData("Done")]
    [InlineData("done.")]
    [InlineData("")]
    public void A_bare_Done_shows_the_last_step_that_ran_instead(string output)
    {
        var item = DayStreamItems.Past(Run(output, ("Open the weather page", null), ("Show a notification", null)), null, null);
        Assert.Equal("Show a notification", item.What);
    }

    [Fact]
    public void Steps_that_failed_or_have_no_title_are_skipped()
    {
        var item = DayStreamItems.Past(Run("Done", ("Copy the text", null), ("Wait", "boom"), ("  ", null)), null, null);
        Assert.Equal("Copy the text", item.What);
    }

    [Fact]
    public void Done_stays_when_there_is_nothing_better()
    {
        Assert.Equal("Done", DayStreamItems.Past(Run("Done"), null, null).What);
        Assert.Equal("Done", DayStreamItems.Past(Run("Done", ("", null)), null, null).What);
        Assert.Equal("", DayStreamItems.Past(Run(""), null, null).What);
    }

    [Fact]
    public void A_real_result_line_and_a_file_changes_summary_win_over_the_steps()
    {
        Assert.Equal("Sent 3 emails", DayStreamItems.Past(Run("Sent 3 emails", ("Send mail", null)), null, null).What);
        var journal = new JournaledRun { RunId = "r", Changes = new[] { new FileChange { Kind = FileChangeKind.Moved, From = "a", Path = "b" } } };
        var bar = RunResultText.ForRun("Morning", "r", journal, _ => true);
        Assert.Equal(bar!.Summary, DayStreamItems.Past(Run("Done", ("Move files", null)), bar, null).What);
    }

    [Fact]
    public void A_long_step_title_is_cut_to_one_short_line()
    {
        var item = DayStreamItems.Past(Run("Done", (new string('x', 300) + "\nmore", null)), null, null);
        Assert.Equal(120, item.What.Length);
    }
}

public class TileInfoFitTests
{
    [Fact]
    public void The_family_name_shows_when_it_fits_beside_the_hotkey()
    {
        var (chip, max) = TileInfoFit.Fit(120, 60, 24, 16, 50, 6);
        Assert.Equal(ChipFit.Name, chip);
        Assert.Equal(54, max);
    }

    [Fact]
    public void The_chip_gives_way_to_its_glyph_and_the_hotkey_keeps_the_rest()
    {
        var (chip, max) = TileInfoFit.Fit(108, 70, 24, 16, 60, 6);
        Assert.Equal(ChipFit.Glyph, chip);
        Assert.Equal(78, max);
    }

    [Fact]
    public void When_even_the_glyph_would_cut_the_hotkey_short_the_chip_shrinks_to_the_bare_glyph_and_stays()
    {
        var (chip, max) = TileInfoFit.Fit(108, 72, 30, 16, 84, 0);
        Assert.Equal(ChipFit.Compact, chip);
        Assert.Equal(92, max);
    }

    [Fact]
    public void Without_a_hotkey_the_name_needs_only_the_row_and_an_unmeasured_row_changes_nothing()
    {
        Assert.Equal(ChipFit.Name, TileInfoFit.Fit(70, 70, 24, 16, 0, 6).Chip);
        Assert.Equal(ChipFit.Glyph, TileInfoFit.Fit(60, 70, 24, 16, 0, 6).Chip);
        Assert.Equal((ChipFit.Name, double.PositiveInfinity), TileInfoFit.Fit(0, 70, 24, 16, 40, 6));
    }
}

public class ShelfPillFitTests
{
    [Theory]
    [InlineData(500, 420, 300, ShelfLabels.All)]       // wide window: every label
    [InlineData(420, 420, 300, ShelfLabels.All)]
    [InlineData(344, 420, 300, ShelfLabels.SelectedOnly)]   // 480 px window: only the lit shelf names itself
    [InlineData(250, 420, 300, ShelfLabels.None)]      // narrower still: icons and counts
    [InlineData(0, 420, 300, ShelfLabels.All)]         // not laid out yet
    public void Labels_give_way_before_anything_is_cut_off(double available, double all, double selected, ShelfLabels expected) =>
        Assert.Equal(expected, ShelfPillFit.Fit(available, all, selected));

    [Fact]
    public void Every_shelf_label_can_collapse_and_every_chip_keeps_its_name_and_tooltip()
    {
        var xaml = System.IO.File.ReadAllText(System.IO.Path.Combine(RepoRoot(), "src", "AutomationPortal.App", "Pages", "LaunchpadPage.xaml"));
        foreach (var label in new[] { "PinnedLabel", "AllLabel", "SnippetsLabel", "GalleryLabel" }) Assert.Contains($"x:Name=\"{label}\"", xaml);
        foreach (var chip in new[] { "PinnedShelf", "AllShelf", "SnippetsShelf", "GalleryShelf" })
        {
            var start = xaml.IndexOf($"x:Name=\"{chip}\"", StringComparison.Ordinal);
            var tag = xaml[start..xaml.IndexOf('>', start)];
            Assert.Contains("AutomationProperties.Name=", tag);
            Assert.Contains("ToolTip=", tag);
        }
        var code = System.IO.File.ReadAllText(System.IO.Path.Combine(RepoRoot(), "src", "AutomationPortal.App", "Pages", "LaunchpadPage.xaml.cs"));
        Assert.Contains("ShelfPillFit.Fit(", code);
    }

    private static string RepoRoot()
    {
        for (var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (System.IO.Directory.Exists(System.IO.Path.Combine(dir.FullName, "src", "AutomationPortal.App"))) return dir.FullName;
        throw new InvalidOperationException("Repository root not found.");
    }
}
