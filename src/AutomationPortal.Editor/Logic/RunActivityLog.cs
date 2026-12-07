namespace AutomationPortal.Editor.Logic;

public enum ActivityState { Running, Done, Failed }

/// <summary>One step occurrence in a run (a step inside a loop gets one entry per pass).</summary>
public sealed record ActivityEntry(string Uid, ActivityState State, TimeSpan Duration, string? Error, string? Note = null);

/// <summary>
/// What the editor's Activity tab shows: one entry per step as it starts and then finishes, oldest first. Callbacks come from
/// worker threads, so every member is safe to call from any thread. Editor-only: nothing here is saved.
/// </summary>
public sealed class RunActivityLog
{
    private readonly object _gate = new();
    private readonly List<ActivityEntry> _entries = new();
    private int _version;

    /// <summary>Goes up on every change, so the UI can tell cheaply whether it has to redraw.</summary>
    public int Version { get { lock (_gate) return _version; } }

    public IReadOnlyList<ActivityEntry> Snapshot() { lock (_gate) return _entries.ToArray(); }

    public void Clear() { lock (_gate) { _entries.Clear(); _version++; } }

    public void Started(string uid)
    {
        lock (_gate) { _entries.Add(new ActivityEntry(uid, ActivityState.Running, TimeSpan.Zero, null)); _version++; }
    }

    /// <summary>Completes the latest running entry of this step; adds one when the start was never seen.</summary>
    public void Finished(string uid, TimeSpan duration, string? error, string? note = null)
    {
        lock (_gate)
        {
            var done = new ActivityEntry(uid, error is null ? ActivityState.Done : ActivityState.Failed, duration, error, note);
            var i = _entries.FindLastIndex(e => e.Uid == uid && e.State == ActivityState.Running);
            if (i >= 0) _entries[i] = done; else _entries.Add(done);
            _version++;
        }
    }

    /// <summary>The text templates for <see cref="Format"/>: {0} is the step number, {1} its title, {2} the time taken, dry-run note or error.</summary>
    public sealed record Templates(string Running, string Done, string Failed, string? DryRun = null);

    /// <summary>One line, such as "Step 3: Rename files - done in 0.4 s".</summary>
    public static string Format(ActivityEntry entry, int number, string title, Templates t, Func<TimeSpan, string> duration) => entry.State switch
    {
        ActivityState.Running => string.Format(t.Running, number, title),
        ActivityState.Done when !string.IsNullOrWhiteSpace(entry.Note) && t.DryRun is { Length: > 0 } dry => string.Format(dry, number, title, entry.Note),
        ActivityState.Done => string.Format(t.Done, number, title, duration(entry.Duration)),
        _ => string.Format(t.Failed, number, title, entry.Error),
    };
}
