using AutomationPortal.App.Logic;
using AutomationPortal.Core;
using Xunit;

namespace AutomationPortal.App.Tests;

public class ScheduleDropStateModelTests
{
    private static readonly DateTime Now = new(2026, 12, 16, 14, 6, 0);
    private static readonly Guid Id = Guid.NewGuid();

    private static ScheduleDropInput Input(string? name = "End of day", int dayOffset = 0, string time = "17:30", bool repeat = false,
        bool paused = false, bool planFull = false, bool already = false) =>
        new(name, Now.Date.AddDays(dayOffset), time, repeat, Now, paused, paused ? "Paused until 15:00" : null, planFull, already);

    [Theory]
    [InlineData("End of day", 0, "17:30", false, false, false, false, ScheduleDropState.Valid, ScheduleDropAction.Schedule)]
    [InlineData("End of day", 2, "08:00", false, false, false, false, ScheduleDropState.Valid, ScheduleDropAction.Schedule)]
    [InlineData("End of day", 0, "17:30", true, false, false, false, ScheduleDropState.Valid, ScheduleDropAction.Schedule)]
    [InlineData("End of day", 0, "9:30", false, false, false, false, ScheduleDropState.PastTime, ScheduleDropAction.NextHour)]
    [InlineData("End of day", 0, "14:06", false, false, false, false, ScheduleDropState.PastTime, ScheduleDropAction.NextHour)]
    [InlineData("End of day", -1, "17:30", false, false, false, false, ScheduleDropState.PastDay, ScheduleDropAction.UseToday)]
    [InlineData("End of day", 0, "half past five", false, false, false, false, ScheduleDropState.InvalidTime, ScheduleDropAction.NextHour)]
    [InlineData("End of day", 0, "25:00", false, false, false, false, ScheduleDropState.InvalidTime, ScheduleDropAction.NextHour)]
    [InlineData("End of day", 0, "17:30", false, false, false, true, ScheduleDropState.AlreadyScheduled, ScheduleDropAction.OpenExisting)]
    [InlineData("End of day", 0, "17:30", false, true, false, false, ScheduleDropState.Paused, ScheduleDropAction.Resume)]
    [InlineData("End of day", 0, "17:30", false, false, true, false, ScheduleDropState.PlanFull, ScheduleDropAction.SeePlans)]
    [InlineData(null, 0, "17:30", false, false, false, false, ScheduleDropState.ShortcutMissing, ScheduleDropAction.Close)]
    public void Each_state_has_one_primary_action_that_moves_it_on(string? name, int day, string time, bool repeat, bool paused, bool planFull, bool already,
        ScheduleDropState state, ScheduleDropAction action)
    {
        var m = ScheduleDropStateModel.Evaluate(Input(name, day, time, repeat, paused, planFull, already));
        Assert.Equal(state, m.State);
        Assert.Equal(action, m.Primary);
        Assert.False(string.IsNullOrWhiteSpace(m.StatusLine));
        Assert.False(string.IsNullOrWhiteSpace(m.PrimaryLabel));
        Assert.False(string.IsNullOrWhiteSpace(m.PrimaryTip));
        Assert.DoesNotContain("Schedule_", m.StatusLine + m.PrimaryLabel + m.PrimaryTip + m.Title);
    }

    [Fact]
    public void Every_cause_has_its_own_status_line()
    {
        var lines = new[]
        {
            Input(), Input(repeat: true), Input(time: "9:30"), Input(dayOffset: -1), Input(time: "nope"), Input(already: true),
            Input(paused: true), Input(planFull: true), Input(name: null),
        }.Select(i => ScheduleDropStateModel.Evaluate(i).StatusLine).ToList();
        Assert.Equal(lines.Count, lines.Distinct().Count());
    }

    [Fact]
    public void A_time_in_the_past_is_refused_with_its_reason_and_cannot_be_scheduled()
    {
        var m = ScheduleDropStateModel.Evaluate(Input(time: "09:00"));
        Assert.Equal(ScheduleDropState.PastTime, m.State);
        Assert.Contains("09:00", m.StatusLine);
        Assert.NotEqual(ScheduleDropAction.Schedule, m.Primary);
        Assert.False(m.ShowMoreOptions);
    }

    [Fact]
    public void A_shortcut_already_scheduled_then_says_so_and_offers_to_open_it()
    {
        var m = ScheduleDropStateModel.Evaluate(Input(already: true));
        Assert.Equal(ScheduleDropState.AlreadyScheduled, m.State);
        Assert.Contains("End of day", m.StatusLine);
        Assert.Contains("17:30", m.StatusLine);
        Assert.Equal(ScheduleDropAction.OpenExisting, m.Primary);
        Assert.False(m.ShowMoreOptions);
    }

    [Fact]
    public void Paused_automations_name_the_pause_and_only_offer_resume()
    {
        var m = ScheduleDropStateModel.Evaluate(Input(paused: true));
        Assert.Equal(ScheduleDropState.Paused, m.State);
        Assert.Contains("Paused until 15:00", m.StatusLine);
        Assert.Equal(ScheduleDropAction.Resume, m.Primary);
        Assert.False(m.ShowTimeField);
        Assert.False(m.ShowRepeat);
        Assert.False(m.ShowMoreOptions);
    }

    [Fact]
    public void Controls_show_only_where_they_work()
    {
        var valid = ScheduleDropStateModel.Evaluate(Input());
        Assert.True(valid.ShowTimeField); Assert.True(valid.ShowRepeat); Assert.True(valid.ShowMoreOptions);
        Assert.Equal(new DateTime(2026, 12, 16, 17, 30, 0), valid.At);

        // "Every day" starts today, so it only makes sense on today.
        var later = ScheduleDropStateModel.Evaluate(Input(dayOffset: 1));
        Assert.True(later.ShowTimeField); Assert.False(later.ShowRepeat); Assert.True(later.ShowMoreOptions);

        var pastDay = ScheduleDropStateModel.Evaluate(Input(dayOffset: -1));
        Assert.False(pastDay.ShowTimeField); Assert.False(pastDay.ShowRepeat); Assert.False(pastDay.ShowMoreOptions);

        var invalid = ScheduleDropStateModel.Evaluate(Input(time: "x"));
        Assert.True(invalid.ShowTimeField); Assert.Null(invalid.At); Assert.False(invalid.ShowMoreOptions);

        Assert.False(ScheduleDropStateModel.Evaluate(Input(planFull: true)).ShowTimeField);
        Assert.False(ScheduleDropStateModel.Evaluate(Input(name: null)).ShowTimeField);
    }

    [Fact]
    public void A_cause_that_cannot_be_fixed_by_the_user_here_beats_a_bad_time()
    {
        Assert.Equal(ScheduleDropState.ShortcutMissing, ScheduleDropStateModel.Evaluate(Input(name: null, paused: true, time: "x")).State);
        Assert.Equal(ScheduleDropState.Paused, ScheduleDropStateModel.Evaluate(Input(paused: true, planFull: true, time: "x")).State);
        Assert.Equal(ScheduleDropState.PlanFull, ScheduleDropStateModel.Evaluate(Input(planFull: true, time: "x")).State);
        Assert.Equal(ScheduleDropState.PastDay, ScheduleDropStateModel.Evaluate(Input(dayOffset: -1, time: "x")).State);
    }

    [Theory]
    [InlineData("9:30", 9, 30)]
    [InlineData("09:30", 9, 30)]
    [InlineData("09.30", 9, 30)]
    [InlineData("0930", 9, 30)]
    [InlineData("17", 17, 0)]
    [InlineData(" 8:05 ", 8, 5)]
    public void Times_are_read_in_common_forms(string text, int h, int m)
    {
        Assert.True(ScheduleDropStateModel.TryParseTime(text, out var t));
        Assert.Equal(new TimeOnly(h, m), t);
    }

    [Theory]
    [InlineData("")]
    [InlineData("24:00")]
    [InlineData("9:75")]
    [InlineData("noon")]
    public void Other_text_is_not_a_time(string text) => Assert.False(ScheduleDropStateModel.TryParseTime(text, out _));

    [Fact]
    public void The_default_time_is_the_next_full_hour_today_and_the_morning_on_another_day()
    {
        Assert.Equal(new DateTime(2026, 12, 16, 15, 0, 0), ScheduleDropStateModel.DefaultAt(Now.Date, Now));
        Assert.Equal(new DateTime(2026, 12, 17, 8, 0, 0), ScheduleDropStateModel.DefaultAt(Now.Date.AddDays(1), Now));
        Assert.Equal(new DateTime(2026, 12, 16, 23, 59, 0), ScheduleDropStateModel.DefaultAt(Now.Date, new DateTime(2026, 12, 16, 23, 20, 0)));
    }

    private static Automation Daily(Guid shortcut, string time, bool enabled = true) => new()
    {
        Enabled = enabled, ShortcutId = shortcut,
        Trigger = new TriggerInstance { TriggerId = "time.daily", Parameters = new Dictionary<string, ParamValue> { ["time"] = ParamValue.Time(time) } },
    };

    [Fact]
    public void Already_scheduled_finds_only_an_enabled_automation_for_that_shortcut_at_that_minute()
    {
        var at = new DateTime(2026, 12, 16, 17, 30, 0);
        var mine = Daily(Id, "17:30");
        Assert.Same(mine, ScheduleDropStateModel.FindScheduled(new[] { mine }, Id, at));
        Assert.True(ScheduleDropStateModel.IsAlreadyScheduled(new[] { mine }, Id, at.AddSeconds(20)));
        Assert.False(ScheduleDropStateModel.IsAlreadyScheduled(new[] { Daily(Id, "17:45") }, Id, at));
        Assert.False(ScheduleDropStateModel.IsAlreadyScheduled(new[] { Daily(Guid.NewGuid(), "17:30") }, Id, at));
        Assert.False(ScheduleDropStateModel.IsAlreadyScheduled(new[] { Daily(Id, "17:30", enabled: false) }, Id, at));
        var onSignIn = new Automation { ShortcutId = Id, Trigger = new TriggerInstance { TriggerId = "system.signIn" } };
        Assert.False(ScheduleDropStateModel.IsAlreadyScheduled(new[] { onSignIn }, Id, at));
    }

    [Fact]
    public void A_drop_builds_the_automation_the_wizard_would_build()
    {
        var at = new DateTime(2026, 12, 16, 17, 30, 0);
        var once = ScheduleDropStateModel.WizardStateFor(Id, at, repeat: false).Build(Id);
        Assert.Equal("time.once", once.Trigger.TriggerId);
        Assert.Equal(Id, once.ShortcutId);
        Assert.True(once.Enabled);
        Assert.Equal(RunMode.Immediately, once.RunMode);
        Assert.Equal(at, ((DateValue)once.Trigger.Parameters["when"]).Value.LocalDateTime);
        Assert.Contains("17:30", AutomationPortal.Triggers.NextScheduledRun.Find("time.once", once.Trigger.Parameters, at.AddHours(-1))!.Value.ToString("HH:mm"));

        var daily = ScheduleDropStateModel.WizardStateFor(Id, at, repeat: true).Build(Id);
        Assert.Equal("time.daily", daily.Trigger.TriggerId);
        Assert.Equal(new TimeOnly(17, 30), ((TimeValue)daily.Trigger.Parameters["time"]).Value);
        Assert.Equal(at, AutomationPortal.Triggers.NextScheduledRun.Find("time.daily", daily.Trigger.Parameters, at.AddHours(-1)));
    }

    [Fact]
    public void A_scheduled_drop_shows_up_as_an_upcoming_row()
    {
        var at = new DateTime(2026, 12, 16, 17, 30, 0);
        var a = ScheduleDropStateModel.WizardStateFor(Id, at, repeat: false).Build(Id);
        var rows = DayStreamItems.Upcoming(new[] { (a, "End of day", "On 17:30", (AutomationPortal.Core.ShortcutFamily?)null) }, Now.Date, Now);
        Assert.Single(rows);
        Assert.Equal(at, rows[0].At);
    }
}
