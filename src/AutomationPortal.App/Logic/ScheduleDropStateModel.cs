using System.Globalization;
using AutomationPortal.Core;
using AutomationPortal.Triggers;

namespace AutomationPortal.App.Logic;

/// <summary>What the "drop to schedule" card is showing.</summary>
public enum ScheduleDropState
{
    /// <summary>The time is ahead and nothing else runs the shortcut then: it can be scheduled.</summary>
    Valid,
    /// <summary>The time field doesn't hold a time of day.</summary>
    InvalidTime,
    /// <summary>The viewed day is over.</summary>
    PastDay,
    /// <summary>The time is already behind us today.</summary>
    PastTime,
    /// <summary>An automation already runs this shortcut at this time.</summary>
    AlreadyScheduled,
    /// <summary>Automations are paused, so a new schedule wouldn't run.</summary>
    Paused,
    /// <summary>The plan has no room for another automation.</summary>
    PlanFull,
    /// <summary>The shortcut is gone from the library.</summary>
    ShortcutMissing,
    /// <summary>automations.json can't be saved right now, so a schedule can't be made.</summary>
    ReadOnly,
}

/// <summary>The one action that moves the card on from its state.</summary>
public enum ScheduleDropAction { Schedule, NextHour, UseToday, Resume, OpenExisting, SeePlans, Close }

public sealed record ScheduleDropInput(
    string? ShortcutName,
    DateTime Day,
    string TimeText,
    bool Repeat,
    DateTime Now,
    bool Paused,
    string? PauseText,
    bool PlanFull,
    bool AlreadyScheduled,
    string? ReadOnlyReason = null);

public sealed record ScheduleDropModel(
    ScheduleDropState State,
    string Title,
    string StatusLine,
    ScheduleDropAction Primary,
    string PrimaryLabel,
    string PrimaryTip,
    /// <summary>The moment the schedule would run at; null when the time can't be read.</summary>
    DateTime? At,
    bool ShowTimeField,
    bool ShowRepeat,
    bool ShowMoreOptions);

/// <summary>
/// The one state model of the schedule card that opens when a tile is dropped on the day stream (or "Schedule…" is chosen on a tile):
/// each state has one status line naming its real cause, one primary action, and only the controls that work in it. Pure, so every
/// state is unit tested. Scheduling only ever creates an automation record.
/// </summary>
public static class ScheduleDropStateModel
{
    private static readonly string[] TimeFormats = { "H:mm", "HH:mm", "H.mm", "HH.mm", "Hmm", "HHmm", "%H", "HH" };

    /// <summary>Reads "9:30", "09.30", "0930" or "9" as a time of day.</summary>
    public static bool TryParseTime(string? text, out TimeOnly time) =>
        TimeOnly.TryParseExact((text ?? "").Trim(), TimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out time);

    /// <summary>The next full hour after <paramref name="now"/>.</summary>
    public static DateTime NextFullHour(DateTime now) => new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0).AddHours(1);

    /// <summary>Where a drop starts: the next full hour today, or the default morning time on another day.</summary>
    public static DateTime DefaultAt(DateTime day, DateTime now)
    {
        if (day.Date == now.Date)
        {
            var next = NextFullHour(now);
            return next.Date == now.Date ? next : now.Date.AddHours(23).AddMinutes(59);   // after 23:00 the next hour is tomorrow
        }
        return day.Date + WhenSummary.DefaultTime.ToTimeSpan();
    }

    public static string TimeText(DateTime at) => at.ToString("HH':'mm", CultureInfo.InvariantCulture);

    /// <summary>True when an automation that is on already runs <paramref name="shortcutId"/> at exactly <paramref name="at"/> (to the minute).</summary>
    public static bool IsAlreadyScheduled(IEnumerable<Automation> automations, Guid shortcutId, DateTime at) => FindScheduled(automations, shortcutId, at) is not null;

    /// <summary>The automation that is on and runs <paramref name="shortcutId"/> at exactly <paramref name="at"/> (to the minute), if any.</summary>
    public static Automation? FindScheduled(IEnumerable<Automation> automations, Guid shortcutId, DateTime at)
    {
        var minute = new DateTime(at.Year, at.Month, at.Day, at.Hour, at.Minute, 0);
        foreach (var a in automations)
        {
            if (!a.Enabled || a.ShortcutId != shortcutId || !DayStreamItems.IsSchedule(a.Trigger.TriggerId)) continue;
            if (NextScheduledRun.Find(a.Trigger.TriggerId, a.Trigger.Parameters, minute.AddSeconds(-1)) is { } next && next == minute) return a;
        }
        return null;
    }

    public static ScheduleDropModel Evaluate(ScheduleDropInput i)
    {
        var day = i.Day.Date;
        var today = i.Now.Date;
        var isToday = day == today;
        var title = Strings.Format("Schedule_Title", i.ShortcutName ?? "");
        var name = i.ShortcutName ?? "";
        var parsed = TryParseTime(i.TimeText, out var time);
        DateTime? at = parsed ? day + time.ToTimeSpan() : null;
        var dayText = day.ToString("dddd d MMMM", CultureInfo.CurrentCulture);

        ScheduleDropState state;
        string status;
        if (i.ShortcutName is null) { state = ScheduleDropState.ShortcutMissing; status = Strings.Get("Schedule_Status_Missing"); }
        else if (i.ReadOnlyReason is { } why) { state = ScheduleDropState.ReadOnly; status = why; }
        else if (i.Paused) { state = ScheduleDropState.Paused; status = Strings.Format("Schedule_Status_Paused", i.PauseText ?? ""); }
        else if (i.PlanFull) { state = ScheduleDropState.PlanFull; status = Strings.Get("Schedule_Status_PlanFull"); }
        else if (day < today) { state = ScheduleDropState.PastDay; status = Strings.Format("Schedule_Status_PastDay", dayText); }
        else if (at is null) { state = ScheduleDropState.InvalidTime; status = Strings.Get("Schedule_Status_InvalidTime"); }
        else if (at <= i.Now) { state = ScheduleDropState.PastTime; status = Strings.Format("Schedule_Status_PastTime", TimeText(at.Value)); }
        else if (i.AlreadyScheduled) { state = ScheduleDropState.AlreadyScheduled; status = Strings.Format("Schedule_Status_Already", name, TimeText(at.Value)); }
        else
        {
            state = ScheduleDropState.Valid;
            status = isToday && i.Repeat
                ? Strings.Format("Schedule_Status_Daily", name, TimeText(at.Value))
                : Strings.Format("Schedule_Status_Once", name, dayText, TimeText(at.Value));
        }

        var primary = state switch
        {
            ScheduleDropState.Valid => ScheduleDropAction.Schedule,
            ScheduleDropState.InvalidTime or ScheduleDropState.PastTime => ScheduleDropAction.NextHour,
            ScheduleDropState.PastDay => ScheduleDropAction.UseToday,
            ScheduleDropState.AlreadyScheduled => ScheduleDropAction.OpenExisting,
            ScheduleDropState.Paused => ScheduleDropAction.Resume,
            ScheduleDropState.PlanFull => ScheduleDropAction.SeePlans,
            _ => ScheduleDropAction.Close,
        };
        var (label, tip) = Labels(primary);
        var editable = state is ScheduleDropState.Valid or ScheduleDropState.InvalidTime or ScheduleDropState.PastTime or ScheduleDropState.AlreadyScheduled;
        return new ScheduleDropModel(state, title, status, primary, label, tip, at,
            ShowTimeField: editable,
            ShowRepeat: editable && isToday,
            ShowMoreOptions: state == ScheduleDropState.Valid);
    }

    public static (string Label, string Tip) Labels(ScheduleDropAction a) => a switch
    {
        ScheduleDropAction.Schedule => (Strings.Get("Schedule_Action_Schedule"), Strings.Get("Schedule_Action_Schedule_Tip")),
        ScheduleDropAction.NextHour => (Strings.Get("Schedule_Action_NextHour"), Strings.Get("Schedule_Action_NextHour_Tip")),
        ScheduleDropAction.UseToday => (Strings.Get("Schedule_Action_Today"), Strings.Get("Schedule_Action_Today_Tip")),
        ScheduleDropAction.Resume => (Strings.Get("DayStream_Action_Resume"), Strings.Get("DayStream_Action_Resume_Tip")),
        ScheduleDropAction.OpenExisting => (Strings.Get("Schedule_Action_Open"), Strings.Get("Schedule_Action_Open_Tip")),
        ScheduleDropAction.SeePlans => (Strings.Get("Schedule_Action_Plans"), Strings.Get("Schedule_Action_Plans_Tip")),
        _ => (Strings.Get("Schedule_Close_Name"), Strings.Get("Schedule_Close_Tip")),
    };

    /// <summary>
    /// The automation for a drop, built by the wizard's own state so it matches what the sheet would save: "on a date and time" for a
    /// single run, or "every day" at the time (starting today) when repeating.
    /// </summary>
    public static AutomationWizardState WizardStateFor(Guid shortcutId, DateTime at, bool repeat)
    {
        var s = new AutomationWizardState { ExistingShortcutId = shortcutId };
        if (repeat)
        {
            s.ChooseTrigger("time.daily");
            s.TriggerValues["time"] = ParamValue.Time(new TimeOnly(at.Hour, at.Minute));
        }
        else
        {
            s.ChooseTrigger("time.once");
            s.TriggerValues["when"] = ParamValue.Date(new DateTimeOffset(new DateTime(at.Year, at.Month, at.Day, at.Hour, at.Minute, 0, DateTimeKind.Local)));
        }
        return s;
    }
}
