using AutomationPortal.Core;
using AutomationPortal.Triggers;
using Xunit;

namespace AutomationPortal.Triggers.Tests;

public class FileArrivedTests
{
    private const string Folder = @"C:\Inbox\";

    private sealed class Probe : IFileProbe
    {
        public Dictionary<string, long> Sizes { get; } = new(StringComparer.OrdinalIgnoreCase);
        public bool Open { get; set; } = true;
        public HashSet<string> Locked { get; } = new(StringComparer.OrdinalIgnoreCase);
        public bool Exists(string path) => Sizes.ContainsKey(path);
        public long? Size(string path) => Sizes.TryGetValue(path, out var s) ? s : null;
        public bool CanOpen(string path) => Open && !Locked.Contains(path);
    }

    private sealed class Sink : ITriggerSink
    {
        public List<ContentValue> Fired { get; } = new();
        public void Fire(ContentValue output, string? description = null) => Fired.Add(output);
        public void ReportProblem(string? message) { }
    }

    private static (FolderTriggerEvents Handler, Sink Sink, Probe Probe, Func<DateTime> Now, Action<TimeSpan> Advance) Make(TimeSpan gap)
    {
        var now = new DateTime(2026, 11, 29, 9, 0, 0, DateTimeKind.Utc);
        var probe = new Probe();
        var sink = new Sink();
        var handler = new FolderTriggerEvents(new FolderChangeBatcher(TimeSpan.FromSeconds(3), probe, now: () => now), sink, new HashSet<string> { "added" }, "Inbox",
            TimeSpan.FromSeconds(3), gap, () => now);
        return (handler, sink, probe, () => now, d => now += d);
    }

    private static void Run(FolderTriggerEvents h, Action<TimeSpan> advance, int seconds)
    {
        for (var i = 0; i < seconds; i++) { advance(TimeSpan.FromSeconds(1)); h.Tick(); }
    }

    [Fact]
    public void It_is_registered_with_a_folder_and_a_throttle_and_watches_only_for_new_files()
    {
        var t = new TriggerRegistry();
        TriggerHost.RegisterProviders(t, new ConditionRegistry());
        var provider = t.Get("file.arrived");
        Assert.NotNull(provider);
        Assert.IsAssignableFrom<IFileWatchTrigger>(provider);
        var keys = provider!.Descriptor.Parameters.Select(p => p.Key).ToArray();
        Assert.Contains("folder", keys);
        Assert.Contains("gap", keys);
        Assert.DoesNotContain("events", keys);
        Assert.Equal(ContentKind.File, provider.Descriptor.OutputKind);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(5, 5)]
    [InlineData(100000, FileArrivedTrigger.MaxGapMinutes)]
    [InlineData(double.NaN, FileArrivedTrigger.DefaultGapMinutes)]
    public void The_gap_is_always_between_one_minute_and_the_maximum(double minutes, double expected) =>
        Assert.Equal(TimeSpan.FromMinutes(expected), FileArrivedTrigger.GapFrom(minutes));

    [Fact]
    public void A_file_that_is_still_being_written_is_not_passed_on_until_it_is_finished()
    {
        var (h, sink, probe, _, advance) = Make(TimeSpan.Zero);
        probe.Sizes[Folder + "a.pdf"] = 10;
        probe.Open = false;
        h.OnCreated(Folder + "a.pdf");
        Run(h, advance, 20);
        Assert.Empty(sink.Fired);
        probe.Open = true;
        Run(h, advance, 8);
        Assert.Equal(Folder + "a.pdf", Assert.Single(sink.Fired).OfType<PathItem>().Single().Path);
    }

    [Fact]
    public void A_file_that_keeps_growing_waits()
    {
        var (h, sink, probe, _, advance) = Make(TimeSpan.Zero);
        probe.Sizes[Folder + "a.zip"] = 1;
        h.OnCreated(Folder + "a.zip");
        for (var i = 0; i < 12; i++) { probe.Sizes[Folder + "a.zip"] += 100; h.OnChanged(Folder + "a.zip"); Run(h, advance, 1); }
        Assert.Empty(sink.Fired);
        Run(h, advance, 8);
        Assert.Single(sink.Fired);
    }

    [Fact]
    public void Runs_are_spaced_out_and_files_that_arrive_meanwhile_go_out_together_afterwards()
    {
        var (h, sink, probe, _, advance) = Make(TimeSpan.FromMinutes(2));
        probe.Sizes[Folder + "1.pdf"] = 1;
        h.OnCreated(Folder + "1.pdf");
        Run(h, advance, 8);
        Assert.Single(sink.Fired);

        probe.Sizes[Folder + "2.pdf"] = 1; probe.Sizes[Folder + "3.pdf"] = 1;
        h.OnCreated(Folder + "2.pdf"); h.OnCreated(Folder + "3.pdf");
        Run(h, advance, 60);
        Assert.Single(sink.Fired);

        Run(h, advance, 70);
        Assert.Equal(2, sink.Fired.Count);
        Assert.Equal(2, sink.Fired[1].OfType<PathItem>().Count());
    }

    [Fact]
    public void A_burst_is_handed_over_five_files_at_a_time_and_no_file_is_forgotten()
    {
        var now = new DateTime(2026, 11, 29, 9, 0, 0, DateTimeKind.Utc);
        var probe = new Probe();
        var sink = new Sink();
        var handler = new FolderTriggerEvents(new FolderChangeBatcher(TimeSpan.FromSeconds(3), probe, now: () => now, maxPerBatch: FileArrivedTrigger.MaxFilesPerFire), sink,
            new HashSet<string> { "added" }, "Inbox", TimeSpan.FromSeconds(3), TimeSpan.FromMinutes(1), () => now);
        for (var i = 0; i < 12; i++) { probe.Sizes[Folder + $"f{i:00}.pdf"] = 1; handler.OnCreated(Folder + $"f{i:00}.pdf"); }
        for (var i = 0; i < 400; i++) { now += TimeSpan.FromSeconds(1); handler.Tick(); }
        Assert.Equal(new[] { 5, 5, 2 }, sink.Fired.Select(f => f.OfType<PathItem>().Count()).ToArray());
        Assert.Equal(12, sink.Fired.SelectMany(f => f.OfType<PathItem>()).Select(p => p.Path).Distinct().Count());
    }

    [Fact]
    public void A_file_that_waits_its_turn_is_never_given_up_on_even_when_it_is_briefly_locked_late()
    {
        var now = new DateTime(2026, 11, 29, 9, 0, 0, DateTimeKind.Utc);
        var start = now;
        var probe = new Probe();
        var sink = new Sink();
        var handler = new FolderTriggerEvents(new FolderChangeBatcher(TimeSpan.FromSeconds(3), probe, now: () => now, maxPerBatch: FileArrivedTrigger.MaxFilesPerFire), sink,
            new HashSet<string> { "added" }, "Inbox", TimeSpan.FromSeconds(3), TimeSpan.FromMinutes(3), () => now);
        for (var i = 0; i < 30; i++) { probe.Sizes[Folder + $"f{i:00}.pdf"] = 1; handler.OnCreated(Folder + $"f{i:00}.pdf"); }
        for (var i = 0; i < 3000; i++)
        {
            now += TimeSpan.FromSeconds(1);
            var elapsed = (now - start).TotalSeconds;
            // Past the ten-minute mark since it arrived, the last file is locked for about a minute while the others still take their turns.
            if (elapsed is > 690 and < 760) probe.Locked.Add(Folder + "f29.pdf"); else probe.Locked.Clear();
            handler.Tick();
        }
        Assert.Equal(30, sink.Fired.SelectMany(f => f.OfType<PathItem>()).Select(p => p.Path).Distinct().Count());
    }
}
