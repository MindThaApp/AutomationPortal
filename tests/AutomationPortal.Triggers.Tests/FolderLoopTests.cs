using AutomationPortal.Core;
using AutomationPortal.Triggers;

namespace AutomationPortal.Triggers.Tests;

/// <summary>A folder automation must not trigger itself on the files its own run writes ("Rename to {date} {name}" in Downloads).</summary>
public class FolderLoopTests
{
    private const string Folder = @"C:\fake\Downloads\";

    private sealed class FakeFolderTrigger : TriggerProvider, IFileWatchTrigger
    {
        public List<ITriggerSink> Sinks { get; } = new();
        public override TriggerDescriptor Descriptor { get; } = new() { Id = "test.folder", Title = "Folder", Category = "Test", OutputKind = ContentKind.File };
        public override IDisposable Start(TriggerConfig config, ITriggerSink sink) { Sinks.Add(sink); return new DisposableAction(() => { }); }
    }

    private sealed class FakeProbe : IFileProbe
    {
        public Dictionary<string, long> Sizes { get; } = new(StringComparer.OrdinalIgnoreCase);
        public bool Exists(string path) => Sizes.ContainsKey(path);
        public long? Size(string path) => Sizes.TryGetValue(path, out var s) ? s : null;
        public bool CanOpen(string path) => true;
    }

    /// <summary>Hands fires to the engine and waits for them, so the test runs step by step.</summary>
    private sealed class WaitingSink : ITriggerSink, ITriggerSinkRunWindow
    {
        private readonly ITriggerSink _inner;
        public WaitingSink(ITriggerSink inner) { _inner = inner; }
        public void Fire(ContentValue output, string? description = null) =>
            ((ITriggerSinkExtras)_inner).FireAndWaitAsync(output, description).GetAwaiter().GetResult();
        public bool IsOwnRunRecent(TimeSpan grace) => ((ITriggerSinkRunWindow)_inner).IsOwnRunRecent(grace);
        public bool WasTouchedByOwnRun(string path) => ((ITriggerSinkRunWindow)_inner).WasTouchedByOwnRun(path);
        public TimeSpan CooldownRemaining() => ((ITriggerSinkRunWindow)_inner).CooldownRemaining();
        public bool IsBusy() => ((ITriggerSinkRunWindow)_inner).IsBusy();
        public void UseQueue(IFileQueueFeedback queue) => ((ITriggerSinkRunWindow)_inner).UseQueue(queue);
        public void NoteLeftOut(string text) => ((ITriggerSinkRunWindow)_inner).NoteLeftOut(text);
    }

    /// <summary>Plays the shortcut: renames every input file to "2026-11-09 name", raising the watcher events a real rename would.</summary>
    private sealed class RenamingRunner : IShortcutRunner
    {
        private readonly FakeProbe _probe;
        public FolderTriggerEvents? Handler { get; set; }
        public List<IReadOnlyList<string>> Runs { get; } = new();
        /// <summary>Something that happens while the shortcut runs (the user saving another file, say).</summary>
        public Action? DuringRun { get; set; }
        /// <summary>Also writes a new file next to each input without giving it back, as a command would ("magick x.pdf x.pdf.jpg").</summary>
        public bool WritesUnreportedCopies { get; set; }
        /// <summary>Replaces each input; the old one gets another name and is still on its way to the Recycle Bin when the run stops waiting.</summary>
        public bool LeavesTheOldOneUnfinished { get; set; }
        /// <summary>For this many runs the shortcut leaves its input alone and says so (a file that is still being written, say).</summary>
        public int LeaveAloneRuns { get; set; }
        /// <summary>What the engine answered each time a file was left alone: true when the folder watch offers it again.</summary>
        public List<bool> LeftAloneAnswers { get; } = new();
        public RenamingRunner(FakeProbe probe) { _probe = probe; }

        public Task<RunResult> RunAsync(Shortcut shortcut, ContentValue input, RunOptions? options = null) => RunAsync(shortcut.Id, input, options);

        public Task<RunResult> RunAsync(Guid shortcutId, ContentValue input, RunOptions? options = null)
        {
            var paths = input.OfType<PathItem>().Select(p => p.Path).ToList();
            Runs.Add(paths);
            var outputs = new List<string>();
            if (LeaveAloneRuns > 0)
            {
                LeaveAloneRuns--;
                foreach (var p in paths) LeftAloneAnswers.Add(options?.Observer?.OnFileNotHandled(p) == true);
                return Task.FromResult(new RunResult { ShortcutId = shortcutId, Source = RunSource.Automation, Status = RunStatus.Succeeded, Started = DateTimeOffset.Now });
            }
            foreach (var p in paths)
            {
                if (LeavesTheOldOneUnfinished)
                {
                    var old = p + " (replaced)";
                    _probe.Sizes[old] = 100;
                    Handler!.OnCreated(old);
                    options?.Observer?.OnFileRecorded(FileChangeKind.RecycleUnfinished, old, p);
                    continue;
                }
                if (WritesUnreportedCopies)
                {
                    _probe.Sizes[p + ".jpg"] = 100;
                    Handler!.OnCreated(p + ".jpg");
                    continue;
                }
                var renamed = Path.Combine(Path.GetDirectoryName(p)!, "2026-11-09 " + Path.GetFileName(p));
                _probe.Sizes[renamed] = _probe.Sizes[p];
                _probe.Sizes.Remove(p);
                Handler!.OnRenamed(p, renamed);
                options?.Observer?.OnFileRecorded(FileChangeKind.Renamed, renamed, p);   // like the Rename step's journal entry
                outputs.Add(renamed);
            }
            // Like the real runner: the Rename step gives back the renamed files.
            options?.Observer?.OnStepFinished("rename", ContentValue.Files(outputs), TimeSpan.Zero, null);
            DuringRun?.Invoke();
            DuringRun = null;
            return Task.FromResult(new RunResult { ShortcutId = shortcutId, Source = RunSource.Automation, Status = RunStatus.Succeeded, Started = DateTimeOffset.Now });
        }
    }

    private sealed class Rig : IDisposable
    {
        public EngineFixture F { get; } = new();
        public FakeProbe Probe { get; } = new();
        public RenamingRunner Runner { get; }
        public FolderTriggerEvents Handler { get; }
        public Automation Automation { get; }

        public Rig(int waitSeconds = 3)
        {
            var trigger = new FakeFolderTrigger();
            F.Triggers.Register(trigger);
            Automation = F.Add(triggerId: "test.folder");
            F.Engine.Reload();
            Runner = new RenamingRunner(Probe);
            F.Host.Services.Runner = Runner;
            // The fake disk: a file's size stands for its identity.
            F.Engine.FileStamps = p => Probe.Sizes.TryGetValue(p, out var s) ? new FileStamp(s, default, default) : null;
            var wait = TimeSpan.FromSeconds(waitSeconds);
            var batcher = new FolderChangeBatcher(wait, Probe, now: () => F.Now.UtcDateTime);
            Handler = new FolderTriggerEvents(batcher, new WaitingSink(trigger.Sinks.Single()), new HashSet<string> { "added" }, "Downloads", wait);
            Runner.Handler = Handler;
        }

        /// <summary>Lets time pass a second at a time, ticking the trigger like its timer does.</summary>
        public void Pass(int seconds)
        {
            for (var i = 0; i < seconds; i++)
            {
                F.Now += TimeSpan.FromSeconds(1);
                Handler.Tick();
            }
        }

        public void Drop(string name, long size = 100)
        {
            Probe.Sizes[Folder + name] = size;
            Handler.OnCreated(Folder + name);
        }

        public void Dispose() => F.Dispose();
    }

    [Theory]
    [InlineData(3)]
    [InlineData(10)] // the renamed file would come out after the 5 s minimum cooldown, so only the run window stops it
    public void A_rename_in_the_watched_folder_does_not_trigger_the_automation_again(int waitSeconds)
    {
        using var r = new Rig(waitSeconds);
        r.Drop("x.pdf");
        r.Pass(20);
        Assert.Single(r.Runner.Runs);
        Assert.True(r.Probe.Exists(Folder + "2026-11-09 x.pdf"));

        // The renamed file, and an event the watcher delivers a moment after the run ended, are the run's own output.
        r.Handler.OnChanged(Folder + "2026-11-09 x.pdf");
        r.Pass(120);
        Assert.Single(r.Runner.Runs);
        Assert.False(r.Probe.Exists(Folder + "2026-11-09 2026-11-09 x.pdf"));

        // A file the user adds later still runs the automation, with just that file.
        r.Drop("y.pdf");
        r.Pass(20);
        Assert.Equal(2, r.Runner.Runs.Count);
        Assert.Equal(new[] { Folder + "y.pdf" }, r.Runner.Runs[1]);
        r.Pass(120);
        Assert.Equal(2, r.Runner.Runs.Count);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(10)]
    public void A_replaced_file_still_on_its_way_to_the_Recycle_Bin_does_not_trigger_the_automation_again(int waitSeconds)
    {
        using var r = new Rig(waitSeconds);
        r.Runner.LeavesTheOldOneUnfinished = true;
        r.Drop("x.pdf");
        r.Pass(20);
        r.Handler.OnChanged(Folder + "x.pdf (replaced)");
        r.Pass(120);
        Assert.Single(r.Runner.Runs);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(10)]
    public void Files_the_user_adds_while_the_shortcut_runs_still_run_it_afterwards(int waitSeconds)
    {
        using var r = new Rig(waitSeconds);
        r.Runner.DuringRun = () => { r.Drop("second.pdf"); r.Drop("third.pdf"); };
        r.Drop("first.pdf");
        r.Pass(60);
        Assert.Equal(2, r.Runner.Runs.Count);
        Assert.Equal(new[] { Folder + "second.pdf", Folder + "third.pdf" }, r.Runner.Runs[1]);
        r.Pass(120);
        Assert.Equal(2, r.Runner.Runs.Count);   // and their renamed copies don't start a third run
    }

    [Fact]
    public void A_batch_that_is_ready_during_the_cooldown_waits_for_it_instead_of_being_dropped()
    {
        using var r = new Rig();
        var a = r.F.Latest(r.Automation).Clone();
        a.CooldownSeconds = 60;
        r.F.Host.Library.SaveAutomation(a);
        r.F.Engine.Reload();

        r.Drop("x.pdf");
        r.Pass(10);
        Assert.Single(r.Runner.Runs);
        r.Drop("y.pdf");
        r.Pass(30);                               // ready long before the minute is up
        Assert.Single(r.Runner.Runs);
        r.Pass(40);
        Assert.Equal(2, r.Runner.Runs.Count);
        Assert.Equal(new[] { Folder + "y.pdf" }, r.Runner.Runs[1]);
    }

    [Fact]
    public void A_command_that_keeps_adding_files_to_the_watched_folder_is_paused_and_the_user_is_told()
    {
        using var r = new Rig();
        r.Runner.WritesUnreportedCopies = true;
        r.Drop("x.pdf");
        r.Pass(30 * 60);   // a slow loop: every run takes the full grace period and cooldown
        Assert.Equal(AutomationEngine.RunawayRuns, r.Runner.Runs.Count);
        var a = r.F.Latest(r.Automation);
        Assert.False(a.Enabled);
        Assert.Equal(AutomationEngine.RanTooOften, a.PausedReason);
        Assert.Contains(r.F.Host.Notifications.Shown, n => n.Title.Contains("paused"));
    }

    [Fact]
    public void What_an_earlier_run_made_is_remembered_so_its_late_file_events_never_start_another_run()
    {
        using var r = new Rig();
        r.Drop("a.pdf");
        r.Pass(30);
        Assert.Single(r.Runner.Runs);
        r.Drop("b.pdf");
        // While the second run works, a late event for the note the FIRST run wrote inside the watched folder arrives.
        var note = Folder + "2026-11-09 a.pdf";
        r.Runner.DuringRun = () => r.Handler.OnCreated(note);
        r.Pass(120);
        r.Pass(600);
        Assert.Equal(2, r.Runner.Runs.Count);
    }

    [Fact]
    public void A_file_the_run_left_alone_is_offered_again_later_but_not_forever()
    {
        using var r = new Rig();
        r.Runner.LeaveAloneRuns = 2;
        r.Drop("big.pdf");
        r.Pass(600);
        Assert.Equal(3, r.Runner.Runs.Count);
        Assert.All(r.Runner.Runs, run => Assert.Equal(new[] { Folder + "big.pdf" }, run));
        r.Runner.LeaveAloneRuns = 1000;
        r.Pass(3600);
        Assert.True(r.Runner.Runs.Count <= 3 + FolderTriggerEvents.MaxRetries);
        Assert.Equal(new[] { true, true }, r.Runner.LeftAloneAnswers);
    }

    [Fact]
    public void A_file_left_alone_every_time_is_offered_five_more_times_and_the_last_answer_is_no()
    {
        using var r = new Rig();
        r.Runner.LeaveAloneRuns = 1000;
        r.Drop("big.pdf");
        r.Pass(3600);
        Assert.Equal(1 + FolderTriggerEvents.MaxRetries, r.Runner.Runs.Count);
        // Offered again five times (the step says "offered again"), then the sixth answer is no (the step says "skipped").
        Assert.Equal(Enumerable.Repeat(true, FolderTriggerEvents.MaxRetries).Append(false), r.Runner.LeftAloneAnswers);
    }

    [Fact]
    public void Retries_start_again_from_zero_once_a_run_handles_the_file()
    {
        using var r = new Rig();
        r.Runner.LeaveAloneRuns = FolderTriggerEvents.MaxRetries;
        r.Drop("a.pdf");
        r.Pass(3600);
        Assert.Equal(FolderTriggerEvents.MaxRetries + 1, r.Runner.Runs.Count);    // the last offer was handled (renamed)
        Assert.All(r.Runner.LeftAloneAnswers, Assert.True);
        // The user puts a new file with the same name in later: it gets the full five offers again.
        r.Runner.LeftAloneAnswers.Clear();
        r.Runner.LeaveAloneRuns = 1;
        r.Drop("a.pdf", 300);
        r.Pass(600);
        Assert.Equal(new[] { true }, r.Runner.LeftAloneAnswers);
    }

    [Fact]
    public void A_new_download_that_reuses_the_name_of_a_file_the_run_moved_away_still_runs()
    {
        using var r = new Rig();
        // The scanner saves scan.pdf again while the run is still renaming the first one.
        r.Runner.DuringRun = () => r.Drop("scan.pdf", 250);
        r.Drop("scan.pdf");
        r.Pass(120);
        Assert.Equal(2, r.Runner.Runs.Count);
        Assert.Equal(new[] { Folder + "scan.pdf" }, r.Runner.Runs[1]);
    }

    [Fact]
    public void A_new_file_saved_over_the_name_the_run_produced_is_not_taken_for_its_output()
    {
        using var r = new Rig();
        r.Drop("x.pdf");
        r.Pass(30);
        Assert.Single(r.Runner.Runs);
        // During the next run, the user saves a different file under the name the first run produced.
        r.Runner.DuringRun = () => r.Drop("2026-11-09 x.pdf", 999);
        r.Drop("y.pdf");
        r.Pass(120);
        Assert.Equal(3, r.Runner.Runs.Count);
        Assert.Equal(new[] { Folder + "2026-11-09 x.pdf" }, r.Runner.Runs[2]);
    }

    [Fact]
    public void A_steady_stream_of_the_users_own_files_is_not_a_loop()
    {
        // A scanner or tethered camera saving a file every 12 seconds for half an hour: 50 runs in any 10 minutes.
        using var r = new Rig();
        for (var i = 0; i < 150; i++)
        {
            r.Drop($"scan {i}.pdf");
            r.Pass(12);
        }
        Assert.Equal(150, r.Runner.Runs.Count);
        Assert.True(r.F.Latest(r.Automation).Enabled);
    }

    [Fact]
    public void An_automation_set_to_run_often_is_never_paused()
    {
        using var r = new Rig();
        var a = r.F.Latest(r.Automation).Clone();
        a.AllowFrequentRuns = true;
        r.F.Host.Library.SaveAutomation(a);
        r.F.Engine.Reload();
        r.Runner.WritesUnreportedCopies = true;
        r.Drop("x.pdf");
        r.Pass(30 * 60);
        Assert.True(r.Runner.Runs.Count > AutomationEngine.RunawayRuns * 2);
        Assert.True(r.F.Latest(r.Automation).Enabled);
        Assert.Null(r.F.Latest(r.Automation).PausedReason);
    }

    private sealed class NamedTrigger : TriggerProvider
    {
        public NamedTrigger(string id) => Descriptor = new() { Id = id, Title = id, Category = "Test" };
        public override TriggerDescriptor Descriptor { get; }
        public override IDisposable Start(TriggerConfig config, ITriggerSink sink) => new DisposableAction(() => { });
    }

    [Fact]
    public async Task Any_other_trigger_that_fires_too_often_is_paused()
    {
        // "When I copy text" running a command that sets the clipboard again: Automation Portal can't tell that copy from the user's.
        using var f = new EngineFixture();
        var a = f.Add();
        f.Engine.Reload();
        var ran = 0;
        for (var i = 0; i < AutomationEngine.RunawayRuns * 2; i++)
        {
            if ((await f.FireAsync(a)).Ran) ran++;
            f.Now += TimeSpan.FromSeconds(1);
        }
        Assert.Equal(AutomationEngine.RunawayRuns, ran);
        Assert.False(f.Latest(a).Enabled);
        Assert.Equal(AutomationEngine.RanTooOften, f.Latest(a).PausedReason);
    }

    [Theory]
    [InlineData("key.shortcut")]
    [InlineData("key.typed")]
    public async Task Hotkeys_and_typed_text_never_trip_the_breaker(string triggerId)
    {
        // The user presses these, often, on purpose.
        using var f = new EngineFixture();
        f.Triggers.Register(new NamedTrigger(triggerId));
        var a = f.Add(triggerId: triggerId);
        f.Engine.Reload();
        for (var i = 0; i < AutomationEngine.RunawayRuns * 2; i++)
        {
            Assert.True((await f.FireAsync(a)).Ran, $"run {i + 1}");
            f.Now += TimeSpan.FromSeconds(1);
        }
        Assert.True(f.Latest(a).Enabled);
    }

    [Fact]
    public async Task Runs_spread_over_more_than_ten_minutes_never_trip_the_breaker()
    {
        using var f = new EngineFixture();
        var a = f.Add();
        f.Engine.Reload();
        for (var i = 0; i < AutomationEngine.RunawayRuns * 3; i++)
        {
            Assert.True((await f.FireAsync(a)).Ran, $"run {i + 1}");
            f.Now += TimeSpan.FromSeconds(11);
        }
        Assert.True(f.Latest(a).Enabled);
    }

    private sealed class BusySink : ITriggerSink, ITriggerSinkRunWindow
    {
        public bool Busy { get; set; }
        public List<ContentValue> Fired { get; } = new();
        public void Fire(ContentValue output, string? description = null) => Fired.Add(output);
        public void ReportProblem(string? message) { }
        public bool IsOwnRunRecent(TimeSpan grace) => false;
        public bool IsBusy() => Busy;
        public List<string> LeftOut { get; } = new();
        public void NoteLeftOut(string text) => LeftOut.Add(text);
    }

    [Fact]
    public void A_file_that_is_never_finished_is_left_out_and_the_activity_says_so()
    {
        var now = new DateTime(2026, 11, 9, 12, 0, 0, DateTimeKind.Utc);
        var probe = new FakeProbe();
        var sink = new BusySink();
        var handler = new FolderTriggerEvents(new FolderChangeBatcher(TimeSpan.FromSeconds(3), probe, now: () => now), sink, new HashSet<string> { "added" }, "Downloads", TimeSpan.FromSeconds(3));
        probe.Sizes[Folder + "a.pdf"] = 1;
        handler.OnCreated(Folder + "a.pdf");
        for (var i = 0; i < 11 * 60; i++) { now += TimeSpan.FromSeconds(1); probe.Sizes[Folder + "a.pdf"]++; handler.Tick(); }
        Assert.Empty(sink.Fired);
        var note = Assert.Single(sink.LeftOut);
        Assert.StartsWith("a.pdf was left out", note);
    }

    [Fact]
    public void Files_that_arrive_while_an_ask_first_prompt_is_open_wait_for_it()
    {
        var now = new DateTime(2026, 11, 9, 12, 0, 0, DateTimeKind.Utc);
        var probe = new FakeProbe();
        var sink = new BusySink { Busy = true };
        var handler = new FolderTriggerEvents(new FolderChangeBatcher(TimeSpan.FromSeconds(3), probe, now: () => now), sink, new HashSet<string> { "added" }, "Downloads", TimeSpan.FromSeconds(3));
        probe.Sizes[Folder + "a.pdf"] = 1;
        handler.OnCreated(Folder + "a.pdf");
        for (var i = 0; i < 30; i++) { now += TimeSpan.FromSeconds(1); handler.Tick(); }
        Assert.Empty(sink.Fired);
        sink.Busy = false;
        for (var i = 0; i < 3; i++) { now += TimeSpan.FromSeconds(1); handler.Tick(); }
        var fired = Assert.Single(sink.Fired);
        Assert.Equal(Folder + "a.pdf", fired.OfType<PathItem>().Single().Path);
    }

    [Fact]
    public void The_batcher_never_drops_paths_and_delivers_a_big_import_in_batches()
    {
        // 2,500 photos copied from a camera card at once.
        var probe = new FakeProbe();
        var batcher = new FolderChangeBatcher(TimeSpan.Zero, probe, stableFor: TimeSpan.Zero);
        for (var i = 0; i < 2500; i++)
        {
            probe.Sizes[Folder + i] = 1;
            batcher.OnCreated(Folder + i);
            batcher.OnChanged(Folder + i);
        }
        var sizes = new List<int>();
        var seen = new HashSet<string>();
        for (var i = 0; i < 10 && batcher.Poll() is { } b; i++)
        {
            sizes.Add(b.Added.Count);
            foreach (var p in b.Added) Assert.True(seen.Add(p));
        }
        Assert.Equal(new[] { FolderChangeBatcher.MaxBatch, FolderChangeBatcher.MaxBatch, 500 }, sizes);
        Assert.False(batcher.HasPending);
    }

    [Fact]
    public void Past_a_full_batch_ready_paths_go_out_even_while_more_keep_arriving()
    {
        var now = new DateTime(2026, 11, 9, 12, 0, 0, DateTimeKind.Utc);
        var probe = new FakeProbe();
        var batcher = new FolderChangeBatcher(TimeSpan.FromSeconds(3), probe, now: () => now, stableFor: TimeSpan.Zero);
        void Add(string name) { probe.Sizes[Folder + name] = 1; batcher.OnCreated(Folder + name); }
        for (var i = 0; i < 1500; i++) Add("a" + i);
        var delivered = new List<string>();
        for (var s = 0; s < 10; s++)
        {
            now += TimeSpan.FromSeconds(1);
            Add("trickle" + s);                       // something new every second, so the folder never goes quiet
            if (batcher.Poll() is { } b) delivered.AddRange(b.Added);
        }
        Assert.Equal(FolderChangeBatcher.MaxBatch, delivered.Count);
        for (var s = 0; s < 5; s++) { now += TimeSpan.FromSeconds(1); if (batcher.Poll() is { } b) delivered.AddRange(b.Added); }
        Assert.Equal(1510, delivered.Distinct().Count());
        Assert.False(batcher.HasPending);
    }

    [Fact]
    public async Task File_watching_automations_get_a_five_second_minimum_cooldown_without_changing_the_stored_value()
    {
        using var r = new Rig();
        var f = r.F;
        Assert.True((await f.FireAsync(r.Automation)).Ran);

        var again = await f.FireAsync(r.Automation);
        Assert.False(again.Ran);
        Assert.Contains("5 seconds", again.SkipReason);

        f.Now += TimeSpan.FromSeconds(6);
        Assert.True((await f.FireAsync(r.Automation)).Ran);
        Assert.Equal(0, f.Latest(r.Automation).CooldownSeconds);

        // Other triggers keep "no cooldown".
        var other = f.Add();
        f.Engine.Reload();
        Assert.True((await f.FireAsync(other)).Ran);
        Assert.True((await f.FireAsync(other)).Ran);
    }
}
