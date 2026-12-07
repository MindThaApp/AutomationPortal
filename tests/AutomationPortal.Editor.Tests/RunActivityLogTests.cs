using AutomationPortal.Editor.Logic;
using Xunit;

namespace AutomationPortal.Editor.Tests;

public class RunActivityLogTests
{
    private static readonly RunActivityLog.Templates T = new("Step {0}: {1} - running", "Step {0}: {1} - done in {2}", "Step {0}: {1} - failed. {2}");

    [Fact]
    public void Start_then_finish_is_one_entry_in_order()
    {
        var log = new RunActivityLog();
        log.Started("a"); log.Finished("a", TimeSpan.FromMilliseconds(400), null);
        log.Started("b");
        var e = log.Snapshot();
        Assert.Equal(new[] { "a", "b" }, e.Select(x => x.Uid));
        Assert.Equal(ActivityState.Done, e[0].State);
        Assert.Equal(ActivityState.Running, e[1].State);
    }

    [Fact]
    public void Failure_keeps_the_message()
    {
        var log = new RunActivityLog();
        log.Started("a"); log.Finished("a", TimeSpan.Zero, "File not found");
        var e = Assert.Single(log.Snapshot());
        Assert.Equal(ActivityState.Failed, e.State);
        Assert.Equal("Step 2: Rename - failed. File not found", RunActivityLog.Format(e, 2, "Rename", T, _ => "x"));
    }

    [Fact]
    public void A_repeated_step_gets_one_entry_per_pass()
    {
        var log = new RunActivityLog();
        log.Started("a"); log.Finished("a", TimeSpan.Zero, null);
        log.Started("a"); log.Finished("a", TimeSpan.Zero, "boom");
        var e = log.Snapshot();
        Assert.Equal(2, e.Count);
        Assert.Equal(ActivityState.Done, e[0].State);
        Assert.Equal(ActivityState.Failed, e[1].State);
    }

    [Fact]
    public void Finish_without_a_start_still_adds_a_line()
    {
        var log = new RunActivityLog();
        log.Finished("a", TimeSpan.FromSeconds(1), null);
        Assert.Single(log.Snapshot());
    }

    [Fact]
    public void Clear_empties_the_log_and_bumps_the_version()
    {
        var log = new RunActivityLog();
        log.Started("a");
        var v = log.Version;
        log.Clear();
        Assert.Empty(log.Snapshot());
        Assert.True(log.Version > v);
    }

    [Fact]
    public void Format_reads_like_a_sentence()
    {
        var done = new ActivityEntry("a", ActivityState.Done, TimeSpan.FromMilliseconds(400), null);
        Assert.Equal("Step 3: Rename files - done in 0.4 s", RunActivityLog.Format(done, 3, "Rename files", T, d => $"{d.TotalSeconds:0.0} s"));
        var running = done with { State = ActivityState.Running };
        Assert.Equal("Step 3: Rename files - running", RunActivityLog.Format(running, 3, "Rename files", T, _ => ""));
    }

    [Fact]
    public void Run_controller_starts_a_fresh_log_each_run()
    {
        var c = new RunController();
        c.OnStepStarted("a"); c.OnStepFinished("a", AutomationPortal.Core.ContentValue.Empty, TimeSpan.Zero, null);
        Assert.Single(c.Activity.Snapshot());
        c.ClearResults();
        Assert.Empty(c.Activity.Snapshot());
    }
}
