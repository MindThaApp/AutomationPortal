using AutomationPortal.Core;
using AutomationPortal.Triggers;

namespace AutomationPortal.Triggers.Tests;

/// <summary>The folder queue's decisions, one rule at a time, and the queue as a whole across long pauses, runs and retries.</summary>
public class FileQueueRulesTests
{
    private static readonly DateTime T0 = new(2026, 11, 29, 9, 0, 0, DateTimeKind.Utc);
    private static readonly QueueTimes Times = new(TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(10), TimeSpan.FromSeconds(30));
    private const string P = @"C:\in\a.pdf";

    private sealed class Disk : IFileProbe
    {
        public Dictionary<string, long> Sizes { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Locked { get; } = new(StringComparer.OrdinalIgnoreCase);
        public int Looks;
        public bool Exists(string path) { Looks++; return Sizes.ContainsKey(path); }
        public long? Size(string path) => Sizes.TryGetValue(path, out var s) ? s : null;
        public bool CanOpen(string path) => !Locked.Contains(path);
    }

    private static Disk With(long size = 10, bool locked = false)
    {
        var d = new Disk();
        d.Sizes[P] = size;
        if (locked) d.Locked.Add(P);
        return d;
    }

    private static (QueuedFile, QueueVerdict) CheckAt(QueuedFile f, DateTime at, IFileProbe disk) => FileQueueRules.Check(f, P, at, Times, disk);

    // ---- events ---------------------------------------------------------------------------------

    [Theory]
    [InlineData(0, 1, 0)]   // added + changed = added
    [InlineData(0, 2, 2)]   // added + removed = removed (came and went)
    [InlineData(1, 0, 0)]   // changed + added = added
    [InlineData(1, 2, 2)]   // changed + removed = removed
    [InlineData(2, 0, 1)]   // removed + added = changed (replaced)
    [InlineData(2, 1, 2)]   // removed + changed = removed
    public void Events_for_a_waiting_path_merge_into_one_entry(int firstKind, int thenKind, int expectedKind)
    {
        var (first, then, expected) = ((FileEventKind)firstKind, (FileEventKind)thenKind, (FileEventKind)expectedKind);
        var f = FileQueueRules.OnEvent(null, first, T0);
        var g = FileQueueRules.OnEvent(f, then, T0.AddSeconds(2));
        Assert.Equal(expected, g.Kind);
        Assert.Equal(T0, g.FirstSeen);
        Assert.Equal(T0.AddSeconds(2), g.LastEvent);
        Assert.Equal(first == FileEventKind.Added, g.IsNew);
    }

    [Fact]
    public void A_new_event_for_a_delivered_file_starts_a_new_round_and_keeps_its_retries()
    {
        var delivered = QueuedFile.Seen(FileEventKind.Added, T0) with { Phase = QueuePhase.Delivered, Retries = 3, EverReady = true, LastChecked = T0 };
        var g = FileQueueRules.OnEvent(delivered, FileEventKind.Changed, T0.AddMinutes(1));
        Assert.Equal(QueuePhase.Waiting, g.Phase);
        Assert.Equal(FileEventKind.Changed, g.Kind);
        Assert.Equal(3, g.Retries);
        Assert.True(g.EverReady);
        Assert.Null(g.LastChecked);
    }

    [Fact]
    public void A_file_removed_after_it_was_handed_over_and_then_created_again_is_new()
    {
        var delivered = QueuedFile.Seen(FileEventKind.Added, T0) with { Phase = QueuePhase.Delivered };
        var removed = FileQueueRules.OnEvent(delivered, FileEventKind.Removed, T0.AddSeconds(1));   // the run moved it away
        Assert.True(removed.HandedOver);
        Assert.Equal(FileEventKind.Added, FileQueueRules.OnEvent(removed, FileEventKind.Added, T0.AddSeconds(2)).Kind);   // a new scan, same name
    }

    // ---- checks -----------------------------------------------------------------------------------

    [Fact]
    public void While_events_still_arrive_nothing_is_checked_and_the_disk_is_not_touched()
    {
        var disk = With();
        var f = QueuedFile.Seen(FileEventKind.Added, T0);
        var (next, v) = CheckAt(f, T0.AddSeconds(2), disk);
        Assert.Equal(QueueVerdict.Wait, v);
        Assert.Equal(0, disk.Looks);
        Assert.Equal(QueueStall.Changing, next.Stall);
        Assert.Equal(T0.AddSeconds(2), next.ChangingSince);   // the clock for files that never stop changing
        Assert.Null(next.FirstNotReady);                       // the ten-minute clock waits for the burst to end
    }

    [Fact]
    public void A_never_ready_file_that_never_stops_changing_is_given_up_after_the_longer_limit()
    {
        var disk = With();
        var f = QueuedFile.Seen(FileEventKind.Changed, T0);
        QueueVerdict v = QueueVerdict.Wait;
        var at = T0;
        for (; at <= T0 + Times.ChangingGiveUpAfter; at = at.AddSeconds(1))
        {
            f = FileQueueRules.OnEvent(f, FileEventKind.Changed, at);   // a log written every second
            (f, v) = CheckAt(f, at, disk);
            Assert.Equal(QueueVerdict.Wait, v);
        }
        f = FileQueueRules.OnEvent(f, FileEventKind.Changed, at);
        (_, v) = CheckAt(f, at.AddSeconds(1), disk);
        Assert.Equal(QueueVerdict.GiveUpChanging, v);
    }

    [Fact]
    public void A_file_ready_once_and_then_held_open_gets_one_notice_and_is_never_given_up()
    {
        var disk = With();
        var (f, _) = CheckAt(QueuedFile.Seen(FileEventKind.Added, T0), T0.AddSeconds(3), disk);
        (f, _) = CheckAt(f, T0.AddSeconds(4), disk);
        Assert.True(f.EverReady);
        disk.Locked.Add(P);
        var notices = 0;
        for (var at = T0.AddSeconds(10); at < T0.AddHours(2); at = at.AddSeconds(10))
        {
            var before = f.StuckNoticeGiven;
            QueueVerdict v;
            (f, v) = CheckAt(f, at, disk);
            Assert.Equal(QueueVerdict.Wait, v);
            Assert.Equal(QueueStall.Locked, f.Stall);
            if (!before && f.StuckNoticeGiven) { notices++; Assert.True(at - T0.AddSeconds(10) >= Times.StuckNoticeAfter); }
        }
        Assert.Equal(1, notices);
    }

    [Fact]
    public void Only_a_file_still_arriving_holds_the_batch()
    {
        var f = QueuedFile.Seen(FileEventKind.Added, T0);
        Assert.True(FileQueueRules.HoldsBatch(f, T0.AddSeconds(2), Times));
        Assert.False(FileQueueRules.HoldsBatch(f, T0 + Times.ArrivalWindow, Times));                    // quiet since: stuck, not arriving
        var chatty = f with { LastEvent = T0 + Times.MaxHold };
        Assert.False(FileQueueRules.HoldsBatch(chatty, T0 + Times.MaxHold, Times));                     // events for too long: a log, not a burst
        Assert.False(FileQueueRules.HoldsBatch(f with { ReadySince = T0 }, T0.AddSeconds(1), Times));   // ready itself
        Assert.False(FileQueueRules.HoldsBatch(f with { Phase = QueuePhase.Delivered }, T0.AddSeconds(1), Times));
    }

    [Fact]
    public void A_stable_openable_file_is_delivered_on_the_second_check()
    {
        var disk = With();
        var (f, v) = CheckAt(QueuedFile.Seen(FileEventKind.Added, T0), T0.AddSeconds(3), disk);
        Assert.Equal(QueueVerdict.Wait, v);                 // size first seen now
        Assert.Equal(T0.AddSeconds(3), f.FirstNotReady);    // the give-up clock starts at this check, not at FirstSeen
        (f, v) = CheckAt(f, T0.AddSeconds(4), disk);
        Assert.Equal(QueueVerdict.Deliver, v);
        Assert.True(f.EverReady);
        Assert.Null(f.FirstNotReady);
    }

    [Fact]
    public void A_file_that_keeps_growing_waits()
    {
        var disk = With(1);
        var f = QueuedFile.Seen(FileEventKind.Added, T0);
        for (var s = 3; s < 20; s++)
        {
            disk.Sizes[P] = s;
            QueueVerdict v;
            (f, v) = CheckAt(f, T0.AddSeconds(s), disk);
            Assert.Equal(QueueVerdict.Wait, v);
        }
    }

    [Fact]
    public void The_give_up_clock_starts_at_the_first_not_ready_check_not_when_the_file_was_first_seen()
    {
        // First seen, then nobody looked for an hour (a long run, a cooldown, an open prompt): the first check never gives up.
        var disk = With(locked: true);
        var (f, v) = CheckAt(QueuedFile.Seen(FileEventKind.Added, T0), T0.AddHours(1), disk);
        Assert.Equal(QueueVerdict.Wait, v);
        Assert.Equal(T0.AddHours(1), f.FirstNotReady);
    }

    [Fact]
    public void A_file_never_ready_through_the_give_up_time_of_regular_checks_is_given_up()
    {
        var disk = With(locked: true);
        var f = QueuedFile.Seen(FileEventKind.Added, T0);
        var at = T0.AddSeconds(3);
        QueueVerdict v;
        (f, v) = CheckAt(f, at, disk);
        while (at < T0.AddSeconds(3) + Times.GiveUpAfter)
        {
            at = at.AddSeconds(10);
            (f, v) = CheckAt(f, at, disk);
            if (at - T0.AddSeconds(3) <= Times.GiveUpAfter) Assert.Equal(QueueVerdict.Wait, v);
        }
        (f, v) = CheckAt(f, at.AddSeconds(10), disk);
        Assert.Equal(QueueVerdict.GiveUp, v);
    }

    [Fact]
    public void A_long_pause_between_checks_restarts_the_give_up_clock()
    {
        var disk = With(locked: true);
        var (f, _) = CheckAt(QueuedFile.Seen(FileEventKind.Added, T0), T0.AddSeconds(3), disk);
        // Nine minutes of checks every 10 s, then a 20-minute pause (a run), then the next check.
        var at = T0.AddSeconds(3);
        for (var i = 0; i < 54; i++) { at = at.AddSeconds(10); (f, _) = CheckAt(f, at, disk); }
        at = at.AddMinutes(20);
        QueueVerdict v;
        (f, v) = CheckAt(f, at, disk);
        Assert.Equal(QueueVerdict.Wait, v);
        Assert.Equal(at, f.FirstNotReady);
        // A pause just under the limit doesn't restart it.
        (f, _) = CheckAt(f, at.AddSeconds(29), disk);
        Assert.Equal(at, f.FirstNotReady);
    }

    [Fact]
    public void A_file_that_has_ever_been_ready_is_never_given_up()
    {
        var disk = With();
        var (f, _) = CheckAt(QueuedFile.Seen(FileEventKind.Added, T0), T0.AddSeconds(3), disk);
        QueueVerdict v;
        (f, v) = CheckAt(f, T0.AddSeconds(4), disk);
        Assert.Equal(QueueVerdict.Deliver, v);
        disk.Locked.Add(P);   // held open again while it waits for its turn
        for (var at = T0.AddSeconds(5); at < T0.AddHours(3); at = at.AddSeconds(10))
        {
            (f, v) = CheckAt(f, at, disk);
            Assert.Equal(QueueVerdict.Wait, v);
        }
    }

    [Fact]
    public void A_new_file_that_vanished_is_gone()
    {
        var (_, v) = CheckAt(QueuedFile.Seen(FileEventKind.Added, T0), T0.AddSeconds(3), new Disk());
        Assert.Equal(QueueVerdict.Gone, v);
        var removedNew = FileQueueRules.OnEvent(QueuedFile.Seen(FileEventKind.Added, T0), FileEventKind.Removed, T0);
        (_, v) = CheckAt(removedNew, T0.AddSeconds(3), new Disk());
        Assert.Equal(QueueVerdict.Gone, v);
    }

    [Fact]
    public void An_existing_file_that_was_removed_is_delivered_as_removed()
    {
        var (f, v) = CheckAt(QueuedFile.Seen(FileEventKind.Removed, T0), T0.AddSeconds(3), new Disk());
        Assert.Equal(QueueVerdict.Deliver, v);
        Assert.Equal(FileEventKind.Removed, f.Kind);
    }

    [Fact]
    public void A_removed_file_that_came_back_counts_as_changed()
    {
        var disk = With();
        var (f, _) = CheckAt(QueuedFile.Seen(FileEventKind.Removed, T0), T0.AddSeconds(3), disk);
        Assert.Equal(FileEventKind.Changed, f.Kind);
        (f, var v) = CheckAt(f, T0.AddSeconds(4), disk);
        Assert.Equal(QueueVerdict.Deliver, v);
    }

    [Fact]
    public void A_delivered_file_is_not_checked()
    {
        var disk = With();
        var f = QueuedFile.Seen(FileEventKind.Added, T0) with { Phase = QueuePhase.Delivered };
        var (next, v) = CheckAt(f, T0.AddMinutes(5), disk);
        Assert.Equal(QueueVerdict.Wait, v);
        Assert.Same(f, next);
        Assert.Equal(0, disk.Looks);
    }

    // ---- left alone and run ended -------------------------------------------------------------

    [Fact]
    public void A_file_left_alone_goes_back_until_the_retries_run_out()
    {
        var f = QueuedFile.Seen(FileEventKind.Added, T0) with { Phase = QueuePhase.Delivered, EverReady = true };
        for (var i = 1; i <= 5; i++)
        {
            var (next, again) = FileQueueRules.LeftAlone(f, T0.AddMinutes(i), 5);
            Assert.True(again);
            Assert.Equal(QueuePhase.Waiting, next!.Phase);
            Assert.Equal(i, next.Retries);
            Assert.True(next.EverReady);
            f = next with { Phase = QueuePhase.Delivered };
        }
        var (last, offered) = FileQueueRules.LeftAlone(f, T0.AddHours(1), 5);
        Assert.False(offered);
        Assert.Null(last);
    }

    [Fact]
    public void A_file_this_watch_never_handed_over_is_not_offered_again()
    {
        var (next, again) = FileQueueRules.LeftAlone(null, T0, 5);
        Assert.False(again);
        Assert.Null(next);
    }

    [Fact]
    public void A_file_already_waiting_again_is_offered_again_without_using_a_retry()
    {
        var f = QueuedFile.Seen(FileEventKind.Changed, T0) with { Retries = 2 };
        var (next, again) = FileQueueRules.LeftAlone(f, T0, 5);
        Assert.True(again);
        Assert.Same(f, next);
    }

    [Fact]
    public void When_the_run_is_over_a_delivered_file_leaves_and_its_retries_go_with_it()
    {
        var f = QueuedFile.Seen(FileEventKind.Added, T0) with { Phase = QueuePhase.Delivered, Retries = 4 };
        Assert.Null(FileQueueRules.RunEnded(f, putBack: false));
    }

    [Fact]
    public void A_run_that_never_started_puts_its_files_back()
    {
        var f = QueuedFile.Seen(FileEventKind.Added, T0) with { Phase = QueuePhase.Delivered, EverReady = true, DeliveredAt = T0 };
        var back = FileQueueRules.RunEnded(f, putBack: true)!;
        Assert.Equal(QueuePhase.Waiting, back.Phase);
        Assert.True(back.EverReady);
    }

    [Fact]
    public void Run_ended_leaves_a_waiting_file_alone()
    {
        var f = QueuedFile.Seen(FileEventKind.Added, T0) with { Retries = 1 };
        Assert.Same(f, FileQueueRules.RunEnded(f, putBack: false));
        Assert.Null(FileQueueRules.RunEnded(null, putBack: false));
    }

    // ---- the queue as a whole -------------------------------------------------------------------

    private sealed class Rig
    {
        public DateTime Now = T0;
        public Disk Disk = new();
        public FolderChangeBatcher Queue;
        public Rig() { Queue = new FolderChangeBatcher(TimeSpan.FromSeconds(3), Disk, now: () => Now) { TrackDelivered = true }; }
        public FileChangeBatch? At(int seconds) { Now = T0.AddSeconds(seconds); return Queue.Poll(); }
    }

    [Fact]
    public void A_file_that_arrives_during_a_long_gap_and_is_still_locked_at_its_first_check_is_not_dropped()
    {
        var r = new Rig();
        r.Disk.Sizes[P] = 5;
        r.Disk.Locked.Add(P);
        r.Queue.OnCreated(P);
        Assert.Null(r.At(20 * 60));          // first check twenty minutes later (cooldown, prompt): still locked
        Assert.True(r.Queue.HasPending);
        Assert.Null(r.At(20 * 60 + 1));
        r.Disk.Locked.Clear();
        Assert.Equal(new[] { P }, r.At(20 * 60 + 2)!.Added);
        Assert.Empty(r.Queue.TakeNotices());
    }

    [Fact]
    public void One_file_open_in_another_app_never_holds_back_the_other_29()
    {
        var r = new Rig();
        const string invoice = @"C:\in\invoice.pdf";
        r.Disk.Sizes[invoice] = 5;
        r.Queue.OnCreated(invoice);
        Assert.Null(r.At(3));
        // Invoice is ready, but 29 more files are just arriving, so the burst is held together.
        r.Now = T0.AddSeconds(3.5);
        var others = Enumerable.Range(1, 29).Select(i => $@"C:\in\scan {i:00}.pdf").ToList();
        foreach (var o in others) { r.Disk.Sizes[o] = 7; r.Queue.OnCreated(o); }
        Assert.Null(r.At(4));
        Assert.True(r.Queue.StateOf(invoice)!.EverReady);
        // Then the user opens invoice.pdf in Word: the other 29 go out without it.
        r.Disk.Locked.Add(invoice);
        FileChangeBatch? batch = null;
        for (var s = 5; s < 15 && batch is null; s++) batch = r.At(s);
        Assert.Equal(others, batch!.Added);
        // Invoice waits as long as Word holds it, is never given up, and the activity says why, once.
        var notices = new List<QueueNotice>();
        for (var s = 20; s < 2 * 3600; s += 10) { Assert.Null(r.At(s)); notices.AddRange(r.Queue.TakeNotices()); }
        Assert.Equal(new[] { new QueueNotice(QueueNoticeKind.OpenElsewhere, invoice) }, notices);
        r.Disk.Locked.Clear();
        Assert.Equal(new[] { invoice }, r.At(2 * 3600)!.Added);
    }

    [Fact]
    public void A_log_that_never_stops_changing_holds_nothing_back_and_is_left_out_with_a_notice()
    {
        var r = new Rig();
        const string log = @"C:\in\app.log";
        var s = 0;
        void Tick() { r.Disk.Sizes[log] = s; r.Queue.OnChanged(log); }
        for (; s < 120; s++) { Tick(); Assert.Null(r.At(s)); }
        r.Disk.Sizes[P] = 5;
        r.Queue.OnCreated(P);
        FileChangeBatch? batch = null;
        for (var until = s + 10; s < until && batch is null; s++) { Tick(); batch = r.At(s); }
        Assert.Equal(new[] { P }, batch!.Added);
        var notices = new List<QueueNotice>();
        for (; s < 3700; s++) { Tick(); r.At(s); notices.AddRange(r.Queue.TakeNotices()); }
        Assert.Equal(new[] { new QueueNotice(QueueNoticeKind.LeftOutChanging, log) }, notices);
    }

    [Fact]
    public void A_full_queue_keeps_the_oldest_files_leaves_out_the_newest_and_says_how_many()
    {
        var r = new Rig();
        r.Queue = new FolderChangeBatcher(TimeSpan.FromSeconds(3), r.Disk, now: () => r.Now, maxQueued: 5) { TrackDelivered = true };
        var names = Enumerable.Range(0, 8).Select(i => $@"C:\in\{i}.pdf").ToList();
        foreach (var n in names) { r.Disk.Sizes[n] = 1; r.Queue.OnCreated(n); }
        r.Queue.OnChanged(names[0]);    // events for a file already waiting still count
        Assert.Equal(new[] { new QueueNotice(QueueNoticeKind.QueueFull, null, 3) }, r.Queue.TakeNotices());
        r.At(3);
        Assert.Equal(names.Take(5), r.At(4)!.Added);
        Assert.Empty(r.Queue.TakeNotices());
    }

    [Fact]
    public void Delivered_files_are_kept_until_the_run_reports_back()
    {
        var r = new Rig();
        r.Disk.Sizes[P] = 5;
        r.Queue.OnCreated(P);
        r.At(3);
        Assert.NotNull(r.At(4));
        Assert.False(r.Queue.HasPending);
        Assert.Equal(QueuePhase.Delivered, r.Queue.StateOf(P)!.Phase);
        Assert.True(r.Queue.OfferAgain(P));
        Assert.Equal(1, r.Queue.StateOf(P)!.Retries);
        Assert.True(r.Queue.HasPending);
        r.Queue.RunEnded(new[] { P }, putBack: false);           // the run that left it alone ends: it stays waiting
        Assert.True(r.Queue.HasPending);
        r.At(10);
        Assert.NotNull(r.At(11));
        r.Queue.RunEnded(new[] { P }, putBack: false);           // handled this time
        Assert.Null(r.Queue.StateOf(P));
    }

    [Fact]
    public void Files_a_run_never_started_for_go_out_again()
    {
        var r = new Rig();
        r.Disk.Sizes[P] = 5;
        r.Queue.OnCreated(P);
        r.At(3);
        Assert.NotNull(r.At(4));
        r.Queue.RunEnded(new[] { P }, putBack: true);
        Assert.Equal(new[] { P }, r.At(5)!.Added);
    }

    [Fact]
    public void Without_feedback_a_delivered_file_leaves_at_once_and_is_not_offered_again()
    {
        var r = new Rig();
        r.Queue.TrackDelivered = false;
        r.Disk.Sizes[P] = 5;
        r.Queue.OnCreated(P);
        r.At(3);
        Assert.NotNull(r.At(4));
        Assert.Null(r.Queue.StateOf(P));
        Assert.False(r.Queue.OfferAgain(P));
    }

    [Fact]
    public void A_delivered_file_whose_run_never_reports_back_is_forgotten_after_a_while()
    {
        var r = new Rig();
        r.Disk.Sizes[P] = 5;
        r.Queue.OnCreated(P);
        r.At(3);
        Assert.NotNull(r.At(4));
        r.At(4 + (int)FolderChangeBatcher.DeliveredKeepFor.TotalSeconds + 1);
        Assert.Null(r.Queue.StateOf(P));
    }
}
