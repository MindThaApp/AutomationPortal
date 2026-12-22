using AutomationPortal.Actions.Documents;
using AutomationPortal.Core;
using AutomationPortal.Triggers;

namespace AutomationPortal.App.Logic;

/// <summary>How a run ended, in the words the stream shows. Status colours (green tick, red cross) are never family colours.</summary>
public enum StreamOutcome { Ran, DidntFinish, YouStopped, StoppedItself }

/// <summary>A run on the day: when, how it ended, what it did, and whether its file changes can be undone.</summary>
public sealed record PastStreamItem(
    string RunId, Guid ShortcutId, string Name, DateTime At, StreamOutcome Outcome, ShortcutFamily? Family,
    string What, string? Note, bool CanUndo, RunRecord Record);

/// <summary>An automation that runs later on the day, as its sentence.</summary>
public sealed record UpcomingStreamItem(Guid AutomationId, Guid ShortcutId, string Name, DateTime At, string When, ShortcutFamily? Family, bool AsksFirst);

/// <summary>An automation started by something happening (an app opening, a device connecting) rather than a time.</summary>
public sealed record EventStreamItem(Guid AutomationId, string When, string ShortcutName, bool Enabled, ShortcutFamily? Family);

/// <summary>
/// Builds the day stream's rows from what already exists: the run history (<see cref="IRunHistory"/>), each run's own record of file
/// changes (the result bar's <see cref="RunResultText"/>), and the automations with the scheduler's own next-run calculation
/// (<see cref="NextScheduledRun"/>). Nothing here keeps a history or undoes anything itself.
/// </summary>
public static class DayStreamItems
{
    /// <summary>Time triggers belong to the stream's timeline; every other trigger is an event, listed under "When something happens".</summary>
    public static bool IsSchedule(string triggerId) => triggerId.StartsWith("time.", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// When an automation next runs on <paramref name="day"/>, from <paramref name="now"/> on for today (from the start of the day for a
    /// later day); null when it doesn't run again that day or isn't a schedule. One row per automation: an every-30-minutes schedule shows
    /// its next time, not 48 rows.
    /// </summary>
    public static DateTime? NextOn(string triggerId, IReadOnlyDictionary<string, ParamValue> values, DateTime day, DateTime now)
    {
        var start = day.Date;
        var end = start.AddDays(1);
        if (end <= now || !IsSchedule(triggerId)) return null;
        var after = now > start ? now : start.AddTicks(-1);
        var next = NextScheduledRun.Find(triggerId, values, after);
        return next is { } n && n >= start && n < end ? n : null;
    }

    /// <summary>The runs that started on the day (local time), oldest first.</summary>
    public static IReadOnlyList<RunRecord> RunsOn(IEnumerable<RunRecord> runs, DateTime day) =>
        runs.Where(r => r.Started.ToLocalTime().Date == day.Date).OrderBy(r => r.Started).ToList();

    public static StreamOutcome OutcomeOf(RunStatus status) => status switch
    {
        RunStatus.Succeeded => StreamOutcome.Ran,
        RunStatus.Failed => StreamOutcome.DidntFinish,
        RunStatus.Cancelled => StreamOutcome.YouStopped,
        _ => StreamOutcome.StoppedItself,
    };

    public static string OutcomeKey(StreamOutcome o) => o switch
    {
        StreamOutcome.Ran => "DayStream_Ran",
        StreamOutcome.DidntFinish => "DayStream_DidntFinish",
        StreamOutcome.YouStopped => "DayStream_YouStopped",
        _ => "DayStream_StoppedItself",
    };

    /// <summary>
    /// One past row. What it did: the file changes from the run's own record ("moved 14 files"), else the problem for a run that didn't
    /// finish, else the first line of its result. Undo only when that record has changes undo can put back by itself.
    /// </summary>
    /// <param name="bar">The result bar's description of the run's file changes (<see cref="RunResultText.ForRun"/>), worked out off the UI thread; null when it changed no files.</param>
    public static PastStreamItem Past(RunRecord r, RunResultBarModel? bar, ShortcutFamily? family)
    {
        var outcome = OutcomeOf(r.Status);
        string what;
        if (bar is not null) what = bar.Summary;
        else if (outcome == StreamOutcome.DidntFinish && !string.IsNullOrWhiteSpace(r.ErrorMessage)) what = FirstLine(RunHistoryActions.Redact(r.ErrorMessage!));
        else
        {
            what = FirstLine(r.OutputPreview);
            // A bare "Done" (or nothing) says little: the run's own step record knows what it did last.
            if (IsBare(what) && LastStepTitle(r) is { } step) what = step;
        }
        return new PastStreamItem(r.RunId, r.ShortcutId, r.ShortcutName, r.Started.ToLocalTime().DateTime, outcome, family, what, bar?.Message, bar?.CanUndo == true, r);
    }

    private static bool IsBare(string line)
    {
        var trimmed = line.TrimEnd('.', '!', ' ');
        return trimmed.Length == 0
            || string.Equals(trimmed, Strings.English("Welcome2_TryDone").TrimEnd('.', '!', ' '), StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, Strings.Get("Welcome2_TryDone").TrimEnd('.', '!', ' '), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The title of the last step that ran without a problem and has a title, from the run's own history record; null when there is none.</summary>
    public static string? LastStepTitle(RunRecord r)
    {
        for (var i = r.Steps.Count - 1; i >= 0; i--)
        {
            var s = r.Steps[i];
            if (!string.IsNullOrEmpty(s.Error) || string.IsNullOrWhiteSpace(s.Title)) continue;
            return FirstLine(s.Title);
        }
        return null;
    }

    /// <summary>The first line of a text, at most 120 characters.</summary>
    public static string FirstLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var line = text.Trim().Split('\n')[0].Trim().TrimEnd('\r');
        return line.Length <= 120 ? line : line[..119] + "…";
    }

    /// <summary>The "when" sentence of an upcoming row: the schedule's own words, then "ask me first" and any conditions.</summary>
    public static string WhenSentence(string scheduleText, bool asksFirst, string conditionsText)
    {
        var parts = new List<string> { scheduleText };
        if (asksFirst) parts.Add(Strings.Get("DayStream_AskMeFirst"));
        if (!string.IsNullOrWhiteSpace(conditionsText)) parts.Add(conditionsText);
        return string.Join(" · ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));
    }

    /// <summary>Upcoming rows, soonest first, for the automations that are on and whose shortcut still exists.</summary>
    public static IReadOnlyList<UpcomingStreamItem> Upcoming(IEnumerable<(Automation Automation, string Name, string When, ShortcutFamily? Family)> automations, DateTime day, DateTime now) =>
        automations.Where(x => x.Automation.Enabled)
            .Select(x => (x, At: NextOn(x.Automation.Trigger.TriggerId, x.Automation.Trigger.Parameters, day, now)))
            .Where(x => x.At is not null)
            .OrderBy(x => x.At)
            .Select(x => new UpcomingStreamItem(x.x.Automation.Id, x.x.Automation.ShortcutId, x.x.Name, x.At!.Value, x.x.When, x.x.Family, x.x.Automation.RunMode == RunMode.AskFirst))
            .ToList();
}
