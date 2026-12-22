namespace AutomationPortal.Triggers;

/// <summary>Spots files that are still being written: browser downloads, temp files, Office lock files, sync placeholders.</summary>
public static class PartialDownloadFilter
{
    private static readonly string[] Extensions =
        { ".crdownload", ".part", ".partial", ".tmp", ".temp", ".download", ".opdownload", ".filepart", ".!ut", ".bc!", ".aria2" };

    public static bool IsPartial(string path)
    {
        var name = Path.GetFileName(path);
        if (name.Length == 0) return false;
        if (AutomationPortal.Core.PathSafety.IsInOwnBackupFolder(path)) return true;   // Automation Portal's own backups of rewritten files
        if (AutomationPortal.Core.PathSafety.IsWorkInProgressName(name)) return true;   // Automation Portal's own temp files and folder copies being built
        if (name.StartsWith("~$", StringComparison.Ordinal)) return true;
        if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase) || name.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase)) return true;
        return Extensions.Any(e => name.EndsWith(e, StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>Looks at files on disk. Replaced by a fake in tests.</summary>
internal interface IFileProbe
{
    bool Exists(string path);
    long? Size(string path);
    /// <summary>True when nothing else holds the file open for writing.</summary>
    bool CanOpen(string path);
}

internal sealed class DiskFileProbe : IFileProbe
{
    public bool Exists(string path) => File.Exists(path);

    public long? Size(string path)
    {
        try { return new FileInfo(path) is { Exists: true } f ? f.Length : null; } catch { return null; }
    }

    public bool CanOpen(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
            return true;
        }
        catch (FileNotFoundException) { return true; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return true; } // can't write-lock it, but it's not being downloaded either
    }
}

internal sealed record FileChangeBatch(IReadOnlyList<string> Added, IReadOnlyList<string> Changed, IReadOnlyList<string> Removed)
{
    public bool IsEmpty => Added.Count + Changed.Count + Removed.Count == 0;
    public IEnumerable<string> All => Added.Concat(Changed).Concat(Removed);
}

internal enum FileEventKind { Added, Changed, Removed }

/// <summary>Where a path stands: waiting to be checked and delivered, or handed to a run that hasn't said yet whether it handled it.</summary>
internal enum QueuePhase { Waiting, Delivered }

/// <summary>Why a waiting file isn't ready.</summary>
internal enum QueueStall
{
    None,
    /// <summary>Still getting events, or its size is still moving.</summary>
    Changing,
    /// <summary>Its size has settled but another app holds it open.</summary>
    Locked,
}

/// <summary>What one check decides for a waiting path.</summary>
internal enum QueueVerdict
{
    /// <summary>Not ready yet (still arriving, growing or held open): stays in the queue.</summary>
    Wait,
    /// <summary>Ready: goes out in the next batch.</summary>
    Deliver,
    /// <summary>The file isn't there any more (appeared and vanished, or renamed away): nothing is left to hand over.</summary>
    Gone,
    /// <summary>Never ready in all the checks of <see cref="QueueTimes.GiveUpAfter"/>: left out, and the user is told.</summary>
    GiveUp,
    /// <summary>Never ready and kept changing for <see cref="QueueTimes.ChangingGiveUpAfter"/> (a log written every second, say): left out, and the user is told.</summary>
    GiveUpChanging,
}

/// <summary>
/// How long the queue waits for what. <see cref="LongPause"/>: a gap between two checks longer than this (a run, its cooldown, an
/// open prompt) restarts the give-up clocks.
/// </summary>
internal sealed record QueueTimes(TimeSpan Debounce, TimeSpan StableFor, TimeSpan GiveUpAfter, TimeSpan LongPause)
{
    /// <summary>A never-ready file that keeps getting events is left out after this long.</summary>
    public TimeSpan ChangingGiveUpAfter { get; init; } = TimeSpan.FromMinutes(60);
    /// <summary>A file that was ready once but has been stuck this long (open in another app, or changing again) gets one activity notice.</summary>
    public TimeSpan StuckNoticeAfter { get; init; } = TimeSpan.FromMinutes(5);
    /// <summary>A waiting file holds back the ready ones only while it is still arriving: within this long of its last event.</summary>
    public TimeSpan ArrivalWindow => Debounce + StableFor + TimeSpan.FromSeconds(1);
    /// <summary>However many files keep arriving, a ready file is never held back longer than this.</summary>
    public TimeSpan MaxHold => Debounce + StableFor + TimeSpan.FromMinutes(1);
}

/// <summary>Everything the queue knows about one path. Immutable: <see cref="FileQueueRules"/> returns the next state.</summary>
internal sealed record QueuedFile
{
    public FileEventKind Kind { get; init; }
    /// <summary>Its first event in this round was "added".</summary>
    public bool IsNew { get; init; }
    public QueuePhase Phase { get; init; }
    public DateTime FirstSeen { get; init; }
    public DateTime LastEvent { get; init; }
    /// <summary>When a check last looked at the file (null: never).</summary>
    public DateTime? LastChecked { get; init; }
    /// <summary>The first check past the event burst, since the last ready check or long pause, that found it not ready: the give-up clock starts here.</summary>
    public DateTime? FirstNotReady { get; init; }
    /// <summary>The first check, since the last ready check or long pause, that found it still getting events: the clock for files that never stop changing.</summary>
    public DateTime? ChangingSince { get; init; }
    /// <summary>Why it isn't ready right now.</summary>
    public QueueStall Stall { get; init; }
    /// <summary>It has been ready once: from then on it is never given up, however long it waits.</summary>
    public bool EverReady { get; init; }
    /// <summary>Ready since this check, while it waits for its batch (null when not ready).</summary>
    public DateTime? ReadySince { get; init; }
    /// <summary>The user has been told it is stuck (once per stuck stretch).</summary>
    public bool StuckNoticeGiven { get; init; }
    public long? LastSize { get; init; }
    public DateTime SizeSince { get; init; }
    /// <summary>How often a run left it alone and it was put back. Cleared once a run handles it.</summary>
    public int Retries { get; init; }
    public DateTime? DeliveredAt { get; init; }
    /// <summary>An earlier round of this path was handed to a run: if the file is then removed and created again, that is a new file.</summary>
    public bool HandedOver { get; init; }

    public static QueuedFile Seen(FileEventKind kind, DateTime now) =>
        new() { Kind = kind, IsNew = kind == FileEventKind.Added, FirstSeen = now, LastEvent = now, SizeSince = now };
}

/// <summary>The queue's decisions, as pure functions of a path's state, the time and what the disk shows. No clock and no state of their own.</summary>
internal static class FileQueueRules
{
    /// <summary>A file-system event for a path (null state: first time seen).</summary>
    public static QueuedFile OnEvent(QueuedFile? f, FileEventKind kind, DateTime now)
    {
        if (f is null) return QueuedFile.Seen(kind, now);
        // Already handed to a run: a new event starts a new round, keeping what is known about the file.
        if (f.Phase == QueuePhase.Delivered) return QueuedFile.Seen(kind, now) with { Retries = f.Retries, EverReady = f.EverReady, HandedOver = true };
        var merged = (f.Kind, kind) switch
        {
            (FileEventKind.Added, FileEventKind.Removed) => FileEventKind.Removed,     // came and went: resolved at check time
            (FileEventKind.Added, _) => FileEventKind.Added,
            (FileEventKind.Changed, FileEventKind.Added) => FileEventKind.Added,
            (FileEventKind.Changed, _) => kind,
            // Deleted and re-created = replaced. After the old file was handed to a run (which moved it away, say), what appears is new.
            (FileEventKind.Removed, FileEventKind.Added) => f.HandedOver ? FileEventKind.Added : FileEventKind.Changed,
            (FileEventKind.Removed, _) => FileEventKind.Removed,
            _ => kind,
        };
        return f with { Kind = merged, LastEvent = now };
    }

    /// <summary>One check of a waiting path. The disk is only asked what is needed (nothing while events still arrive).</summary>
    public static (QueuedFile Next, QueueVerdict Verdict) Check(QueuedFile f, string path, DateTime now, QueueTimes t, IFileProbe probe)
    {
        if (f.Phase != QueuePhase.Waiting) return (f, QueueVerdict.Wait);
        // After a long pause between checks, what was seen before it says nothing about how long the file has been stuck.
        var restart = f.LastChecked is { } last && now - last > t.LongPause;
        f = f with { LastChecked = now, FirstNotReady = restart ? null : f.FirstNotReady, ChangingSince = restart ? null : f.ChangingSince };
        if (now - f.LastEvent < t.Debounce)
            return NotReady(f with { ChangingSince = f.ChangingSince ?? now, Stall = QueueStall.Changing }, now, t);

        var exists = probe.Exists(path);
        if (f.Kind == FileEventKind.Removed)
        {
            if (!exists) return (f, f.IsNew ? QueueVerdict.Gone : QueueVerdict.Deliver);
            f = f with { Kind = FileEventKind.Changed }; // it came back
        }
        if (!exists) return (f, QueueVerdict.Gone);

        var size = probe.Size(path);
        if (size != f.LastSize) f = f with { LastSize = size, SizeSince = now };
        var settled = now - f.SizeSince >= t.StableFor;
        if (settled && probe.CanOpen(path))
            return (f with
            {
                EverReady = true, FirstNotReady = null, ChangingSince = null, Stall = QueueStall.None, StuckNoticeGiven = false,
                ReadySince = f.ReadySince ?? now,
            }, QueueVerdict.Deliver);
        return NotReady(f with { FirstNotReady = f.FirstNotReady ?? now, Stall = settled ? QueueStall.Locked : QueueStall.Changing }, now, t);
    }

    private static (QueuedFile, QueueVerdict) NotReady(QueuedFile f, DateTime now, QueueTimes t)
    {
        f = f with { ReadySince = null };
        if (!f.EverReady)
        {
            if (f.FirstNotReady is { } a && now - a > t.GiveUpAfter) return (f, QueueVerdict.GiveUp);
            if (f.ChangingSince is { } c && now - c > t.ChangingGiveUpAfter) return (f, QueueVerdict.GiveUpChanging);
            return (f, QueueVerdict.Wait);
        }
        // Ready once, so never given up: after a long while stuck, the user is told once why it waits.
        var stuckSince = Earliest(f.FirstNotReady, f.ChangingSince);
        if (!f.StuckNoticeGiven && stuckSince is { } s && now - s >= t.StuckNoticeAfter) f = f with { StuckNoticeGiven = true };
        return (f, QueueVerdict.Wait);
    }

    private static DateTime? Earliest(DateTime? a, DateTime? b) => a is null ? b : b is null ? a : a < b ? a : b;

    /// <summary>
    /// True when this waiting file may hold back the ready ones, so a burst still goes out as one batch: only while it is still
    /// arriving. A file that is open in another app, or one that never stops changing, never holds anything back.
    /// </summary>
    public static bool HoldsBatch(QueuedFile f, DateTime now, QueueTimes t) =>
        f.Phase == QueuePhase.Waiting && f.ReadySince is null && now - f.LastEvent < t.ArrivalWindow && now - f.FirstSeen < t.MaxHold;

    /// <summary>A run was handed the file and left it alone (still being written). True: it goes back in the queue and will be offered again.</summary>
    public static (QueuedFile? Next, bool OfferedAgain) LeftAlone(QueuedFile? f, DateTime now, int maxRetries)
    {
        if (f is null) return (null, false);                       // not from this watch (or long forgotten): nobody offers it again
        if (f.Phase == QueuePhase.Waiting) return (f, true);       // new events already put it back
        if (f.Retries >= maxRetries) return (null, false);         // offered often enough
        return (QueuedFile.Seen(FileEventKind.Added, now) with { Retries = f.Retries + 1, EverReady = f.EverReady }, true);
    }

    /// <summary>The run for a delivered file is over. Put back (the run never started: busy or cooling down) keeps it waiting; otherwise it leaves the queue and its retries are cleared.</summary>
    public static QueuedFile? RunEnded(QueuedFile? f, bool putBack)
    {
        if (f is null || f.Phase != QueuePhase.Delivered) return f;
        return putBack ? f with { Phase = QueuePhase.Waiting, DeliveredAt = null } : null;
    }
}

/// <summary>What the queue wants the user told.</summary>
internal enum QueueNoticeKind
{
    /// <summary>Never ready in all the checks of the give-up time: left out.</summary>
    LeftOut,
    /// <summary>Never ready and never stopped changing: left out.</summary>
    LeftOutChanging,
    /// <summary>Ready once, now held open by another app for a long while: still waiting.</summary>
    OpenElsewhere,
    /// <summary>Ready once, now changing again for a long while: still waiting.</summary>
    KeepsChanging,
    /// <summary>New files that didn't fit in the queue (<see cref="QueueNotice.Count"/> of them): left out.</summary>
    QueueFull,
}

internal sealed record QueueNotice(QueueNoticeKind Kind, string? Path, int Count = 1);

/// <summary>How the engine tells a folder watch what became of the files it handed over.</summary>
internal interface IFileQueueFeedback
{
    /// <summary>A step left this file alone for now (still being written). True when the watch will offer it again.</summary>
    bool OfferAgain(string path);
    /// <summary>The fire that carried these files is over. <paramref name="putBack"/>: the run never started (busy or cooling down), so they wait again.</summary>
    void RunEnded(IReadOnlyList<string> paths, bool putBack);
}

/// <summary>
/// Turns a flood of file-system events into calm batches: partial downloads are ignored, a file is only reported once its size
/// has stopped changing and it can be opened, and what arrives together becomes one batch. A file that is stuck (open in another
/// app, never done changing) never holds back the others.
/// Holds the whole queue state (one <see cref="QueuedFile"/> per path); every decision is made by <see cref="FileQueueRules"/>.
/// Feed events, call <see cref="Poll"/> whenever a run could start.
/// </summary>
internal sealed class FolderChangeBatcher : IFileQueueFeedback
{
    /// <summary>
    /// A batch holds at most this many paths (a watcher can ask for fewer: the ones left over stay waiting here and go out in the next batch).
    /// When more than this many wait, the ready ones are delivered in batches of this size, one after another, even while others are still arriving.
    /// </summary>
    internal const int MaxBatch = 1000;
    /// <summary>The most paths one watch keeps. Past it, the oldest are kept and new ones are left out, and the user is told how many.</summary>
    internal const int DefaultMaxQueued = 10_000;
    /// <summary>How many times a file a run left alone (still being written) is offered again.</summary>
    internal const int MaxRetries = 5;
    internal static readonly TimeSpan DefaultLongPause = TimeSpan.FromSeconds(30);
    /// <summary>A delivered file whose run never reported back is forgotten after this long.</summary>
    internal static readonly TimeSpan DeliveredKeepFor = TimeSpan.FromHours(6);

    private readonly int _maxPerBatch;
    private readonly int _maxQueued;
    private readonly QueueTimes _times;
    private readonly IFileProbe _probe;
    private readonly Func<DateTime> _now;
    private readonly Func<string, bool> _accept;
    private readonly Dictionary<string, QueuedFile> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<QueueNotice> _notices = new();
    private int _leftOutFull;
    private readonly object _gate = new();

    public FolderChangeBatcher(TimeSpan debounce, IFileProbe probe, Func<string, bool>? accept = null, Func<DateTime>? now = null,
        TimeSpan? stableFor = null, TimeSpan? giveUpAfter = null, int maxPerBatch = MaxBatch, TimeSpan? longPause = null, int maxQueued = DefaultMaxQueued)
    {
        _maxPerBatch = Math.Clamp(maxPerBatch, 1, MaxBatch);
        _maxQueued = Math.Max(1, maxQueued);
        _probe = probe;
        _accept = accept ?? (_ => true);
        _now = now ?? (() => DateTime.UtcNow);
        _times = new QueueTimes(debounce, stableFor ?? TimeSpan.FromSeconds(1), giveUpAfter ?? TimeSpan.FromMinutes(10), longPause ?? DefaultLongPause);
    }

    public QueueTimes Times => _times;
    public int MaxQueued => _maxQueued;

    /// <summary>
    /// On when someone reports back what became of delivered files (<see cref="IFileQueueFeedback"/>): delivered paths are then kept
    /// (with their retry count) until <see cref="RunEnded"/>. Off: a delivered path leaves the queue at once.
    /// </summary>
    public bool TrackDelivered { get; set; }

    public bool HasPending { get { lock (_gate) return _files.Values.Any(f => f.Phase == QueuePhase.Waiting); } }

    internal QueuedFile? StateOf(string path) { lock (_gate) return _files.GetValueOrDefault(path); }

    /// <summary>Takes a path out of the queue (a file the automation made itself must not start it again).</summary>
    public void Forget(string path) { lock (_gate) _files.Remove(path); }

    public void OnCreated(string path) => Note(path, FileEventKind.Added);
    public void OnChanged(string path) => Note(path, FileEventKind.Changed);
    public void OnDeleted(string path) => Note(path, FileEventKind.Removed);

    /// <summary>A rename counts as the new name appearing (a finished download is its .crdownload renamed) and the old name leaving.</summary>
    public void OnRenamed(string oldPath, string newPath)
    {
        OnDeleted(oldPath);
        OnCreated(newPath);
    }

    private void Note(string path, FileEventKind kind)
    {
        if (PartialDownloadFilter.IsPartial(path) || !_accept(path)) return;
        lock (_gate)
        {
            var known = _files.GetValueOrDefault(path);
            // Full: the paths already waiting stay, a new one is left out (and counted, so the user is told).
            if (known is null && _files.Count >= _maxQueued) { _leftOutFull++; return; }
            _files[path] = FileQueueRules.OnEvent(known, kind, _now());
        }
    }

    /// <summary>What the user should be told since the last call (files left out, files stuck for a long while), taken once.</summary>
    public IReadOnlyList<QueueNotice> TakeNotices()
    {
        lock (_gate)
        {
            if (_leftOutFull > 0) { _notices.Add(new QueueNotice(QueueNoticeKind.QueueFull, null, _leftOutFull)); _leftOutFull = 0; }
            if (_notices.Count == 0) return Array.Empty<QueueNotice>();
            var list = _notices.ToList();
            _notices.Clear();
            return list;
        }
    }

    public bool OfferAgain(string path)
    {
        lock (_gate)
        {
            var (next, again) = FileQueueRules.LeftAlone(_files.GetValueOrDefault(path), _now(), MaxRetries);
            if (next is null) _files.Remove(path); else _files[path] = next;
            return again;
        }
    }

    public void RunEnded(IReadOnlyList<string> paths, bool putBack)
    {
        lock (_gate)
            foreach (var path in paths)
            {
                if (!_files.TryGetValue(path, out var f)) continue;
                if (FileQueueRules.RunEnded(f, putBack) is { } next) _files[path] = next; else _files.Remove(path);
            }
    }

    /// <summary>Returns the next finished batch, or null while nothing is ready or files that belong with it are still arriving.</summary>
    public FileChangeBatch? Poll()
    {
        lock (_gate)
        {
            if (_files.Count == 0) return null;
            var now = _now();
            var ready = new List<string>();
            var holding = false;
            var heldTooLong = false;
            var waitingCount = 0;

            foreach (var (path, f) in _files.ToList())
            {
                if (f.Phase == QueuePhase.Delivered)
                {
                    if (now - f.DeliveredAt > DeliveredKeepFor) _files.Remove(path);
                    continue;
                }
                var (next, verdict) = FileQueueRules.Check(f, path, now, _times, _probe);
                _files[path] = next;
                if (!f.StuckNoticeGiven && next.StuckNoticeGiven)
                    _notices.Add(new QueueNotice(next.Stall == QueueStall.Locked ? QueueNoticeKind.OpenElsewhere : QueueNoticeKind.KeepsChanging, path));
                switch (verdict)
                {
                    case QueueVerdict.Deliver:
                        ready.Add(path);
                        waitingCount++;
                        if (now - next.ReadySince >= _times.MaxHold) heldTooLong = true;
                        break;
                    case QueueVerdict.Wait:
                        waitingCount++;
                        if (FileQueueRules.HoldsBatch(next, now, _times)) holding = true;
                        break;
                    case QueueVerdict.Gone: _files.Remove(path); break;
                    case QueueVerdict.GiveUp: _files.Remove(path); _notices.Add(new QueueNotice(QueueNoticeKind.LeftOut, path)); break;
                    case QueueVerdict.GiveUpChanging: _files.Remove(path); _notices.Add(new QueueNotice(QueueNoticeKind.LeftOutChanging, path)); break;
                }
            }

            if (ready.Count == 0) return null;
            // Files still arriving hold the batch, so a burst usually becomes one batch. Never for long, and never past MaxBatch
            // waiting paths; a file that is stuck (open elsewhere, never done changing) never holds anything back.
            if (holding && !heldTooLong && waitingCount <= MaxBatch) return null;

            var added = new List<string>();
            var changed = new List<string>();
            var removed = new List<string>();
            foreach (var path in ready.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).Take(_maxPerBatch))
            {
                var f = _files[path];
                switch (f.Kind)
                {
                    case FileEventKind.Added: added.Add(path); break;
                    case FileEventKind.Changed: changed.Add(path); break;
                    default: removed.Add(path); break;
                }
                if (TrackDelivered) _files[path] = f with { Phase = QueuePhase.Delivered, DeliveredAt = now, ReadySince = null };
                else _files.Remove(path);
            }
            return new FileChangeBatch(added, changed, removed);
        }
    }
}
