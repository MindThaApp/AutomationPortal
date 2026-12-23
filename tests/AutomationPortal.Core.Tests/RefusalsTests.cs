using AutomationPortal.TestSupport;
using Xunit;

namespace AutomationPortal.Core.Tests;

public class RefusalsTests
{
    [Fact]
    public void A_refusal_is_reported_with_what_was_refused_even_when_the_code_swallowed_it()
    {
        var own = new Refusals();   // not the run's own list, which would fail this run
        Assert.Null(own.Problem());
        own.Add("the real thing");
        Assert.Equal(1, own.Unexpected);
        Assert.Contains("the real thing", own.Problem());
        Assert.Contains(nameof(A_refusal_is_reported_with_what_was_refused_even_when_the_code_swallowed_it), own.Problem());
    }

    [Fact]
    public async Task A_refusal_a_test_expects_does_not_count()
    {
        var own = new Refusals();
        Refusals.Throws<InvalidOperationException>(() => { own.Add("a"); throw new InvalidOperationException(); });
        await Refusals.ThrowsAsync<InvalidOperationException>(async () => { await Task.Yield(); own.Add("b"); throw new InvalidOperationException(); });
        Assert.Equal((2, 0), (own.Expected, own.Unexpected));
        Assert.Null(own.Problem());
        own.Add("c");   // expecting ends with the check
        Assert.Equal(1, own.Unexpected);
    }

    [Fact]
    public async Task A_task_started_inside_a_check_stops_expecting_when_the_check_ends()
    {
        var own = new Refusals();
        var checkEnded = new TaskCompletionSource();
        var later = Task.CompletedTask;
        Refusals.Throws<InvalidOperationException>(() =>
        {
            later = Task.Run(async () => { await checkEnded.Task; own.Add("late"); });
            throw new InvalidOperationException();
        });
        checkEnded.SetResult();
        await later;
        Assert.Equal((0, 1), (own.Expected, own.Unexpected));
    }

    [Fact]
    public void The_guard_tells_the_run_about_each_refusal()
    {
        Assert.Equal(RealDataGuard.RefusedSlot, Refusals.Slot);
        var before = Refusals.OfThisRun.Expected;
        Refusals.Throws<RealDataAccessException>(() => { RealDataGuard.Check("a folder"); return null; });
        Assert.True(Refusals.OfThisRun.Expected > before);
    }
}
