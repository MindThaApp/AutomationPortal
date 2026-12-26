using AutomationPortal.Actions.Documents;
using AutomationPortal.Core;

namespace AutomationPortal.App.Logic;

/// <summary>
/// What the result bar (and the toast when the window is hidden) says after a run that changed files.
/// <see cref="CanUndo"/> is true only when this run's own record has changes that undo can put back by itself.
/// </summary>
public sealed record RunResultBarModel(string RunId, string ShortcutName, string Summary, string? Message, bool CanUndo)
{
    /// <summary>"Tidy Downloads" moved 14 files.</summary>
    public string Title => Strings.Format("RunResultText_Title", ShortcutName, Summary);
}

/// <summary>The sentences for the result bar after a run, and for what an Undo from it did.</summary>
public static class RunResultText
{
    /// <summary>
    /// The bar for a run that finished: null when the run's record has no file changes, so there is nothing to undo or report.
    /// </summary>
    /// <param name="canRecycle">Whether the drive of a path has a Recycle Bin. Tests pass their own.</param>
    public static RunResultBarModel? ForRun(string shortcutName, string runId, JournaledRun? run, Func<string, bool>? canRecycle = null)
    {
        if (run is null || run.Changes.Count == 0 || !string.Equals(run.RunId, runId, StringComparison.Ordinal)) return null;
        var plan = canRecycle is null ? FileUndo.Plan(run) : FileUndo.Plan(run, canRecycle);
        var canUndo = FileUndo.CanUndo(run) && plan.Any(s => s.Automatic);
        string? message = null;
        if (run.UndoneAt is not null) message = Strings.Get("RunResultText_TheseChangesWereAlready");
        else if (!canUndo) message = Strings.Get("RunResultText_TheseChangesCantBe");
        else if (plan.Any(s => !s.Automatic)) message = Strings.Get("RunResultText_UndoPutsBackWhat");
        return new RunResultBarModel(runId, shortcutName, Summary(run.Changes), message, canUndo);
    }

    /// <summary>Runs that report their file changes with a result bar or toast. The editor has its own results; nested and command-line runs report to their caller.</summary>
    public static bool Reports(RunSource source) => source is RunSource.Library or RunSource.Hotkey or RunSource.QuickRun or RunSource.Automation
        or RunSource.SendTo or RunSource.Link or RunSource.Reminder;

    /// <summary>"moved 14 files and renamed 2 files": what a run's changes amount to, in the order they first happened.</summary>
    public static string Summary(IReadOnlyList<FileChange> changes)
    {
        var parts = changes.GroupBy(c => c.Kind).Select(g => Phrase(g.Key, g.Count())).ToList();
        if (parts.Count == 0) return Strings.Get("RunResultText_NoFiles");
        var list = parts[0];
        for (var i = 1; i < parts.Count; i++)
            list = Strings.Format(i == parts.Count - 1 ? "RunResultText_ListLast" : "RunResultText_ListMore", list, parts[i]);
        return list;
    }

    private static string Counted(string key, int n) => n == 1 ? Strings.Get(key + "_One") : Strings.Format(key + "_Many", n);

    private static string Phrase(FileChangeKind kind, int n) => kind switch
    {
        FileChangeKind.Created => Counted("RunResultText_Made", n),
        FileChangeKind.Moved => Counted("RunResultText_Moved", n),
        FileChangeKind.Renamed => Counted("RunResultText_Renamed", n),
        FileChangeKind.Recycled => Counted("RunResultText_Recycled", n),
        FileChangeKind.Deleted => Counted("RunResultText_Deleted", n),
        FileChangeKind.MovedPartly => Counted("RunResultText_MovedPartly", n),
        FileChangeKind.GoneUnconfirmed => Counted("RunResultText_GoneUnconfirmed", n),
        FileChangeKind.RecycleUnfinished => Counted("RunResultText_RecycleUnfinished", n),
        FileChangeKind.Replaced => Counted("RunResultText_Replaced", n),
        _ => Counted("RunResultText_Changed", n),
    };

    /// <summary>How many lines of "not put back" the bar lists before pointing to the details.</summary>
    public const int MaxListed = 4;

    /// <summary>
    /// What an undo did, item by item: everything put back, or exactly which items were and weren't, and why.
    /// <c>Done</c> is true only when everything was put back; callers decide by it, never by the title, which is translated.
    /// </summary>
    public static (string Title, string Message, bool Done) UndoReport(IReadOnlyList<UndoOutcome> results)
    {
        var done = results.Count(r => r.Done);
        if (results.Count > 0 && done == results.Count)
            return (Strings.Get("RunResultText_Undone"), results.Count == 1 ? Strings.Get("RunResultText_ChangePutBack") : Strings.Format("RunResultText_AllPutBack", results.Count), true);

        var title = done == 0 ? Strings.Get("RunResultText_NothingPutBack") : Strings.Format("RunResultText_PutBackSome", done, results.Count);
        var missed = results.Where(r => !r.Done).ToList();
        var lines = new List<string> { Strings.Get("RunResultText_NotPutBack") };
        foreach (var r in missed.Take(MaxListed))
            lines.Add("• " + (r.Step.Automatic ? $"{ItemName(r.Step.Change)}: {r.Problem}" : r.Step.Description));
        if (missed.Count > MaxListed) lines.Add(Strings.Format("RunResultText_AndMore", missed.Count - MaxListed));
        lines.Add(Strings.Get("RunResultText_NothingWasOverwritten"));
        return (title, string.Join("\n", lines), false);
    }

    private static string ItemName(FileChange c)
    {
        var name = Path.GetFileName(c.Path.TrimEnd('\\', '/'));
        return name.Length == 0 ? c.Path : $"'{name}'";
    }
}
