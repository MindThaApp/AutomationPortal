using AutomationPortal.App.Infrastructure;
using Xunit;

namespace AutomationPortal.App.Tests;

public class StartupDeferrerTests
{
    [Fact]
    public async Task Queued_work_waits_for_first_paint_and_runs_once()
    {
        var events = new List<string>();
        using var bgDone = new ManualResetEventSlim();
        using var deferrer = new StartupDeferrer(onError: ex => throw ex);

        deferrer.QueueUi(_ => events.Add("ui-1"));
        deferrer.QueueUi(_ => events.Add("ui-2"));
        deferrer.QueueBackground(_ =>
        {
            events.Add("bg-1");
            bgDone.Set();
            return Task.CompletedTask;
        });

        Assert.Empty(events);
        Assert.False(deferrer.HasPainted);

        deferrer.MarkFirstPaint();
        deferrer.MarkFirstPaint(); // idempotent

        Assert.True(deferrer.HasPainted);
        Assert.True(bgDone.Wait(TimeSpan.FromSeconds(5)));
        Assert.Equal(2, events.Count(e => e.StartsWith("ui-", StringComparison.Ordinal)));
        Assert.Equal("ui-1", events[0]);
        Assert.Equal("ui-2", events[1]);
        Assert.Single(events, e => e == "bg-1");

        // Post-paint items run immediately.
        var afterRan = false;
        deferrer.QueueUi(_ => afterRan = true);
        Assert.True(afterRan);

        var bgAfter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        deferrer.QueueBackground(_ => { bgAfter.TrySetResult(); return Task.CompletedTask; });
        await bgAfter.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void Dispose_before_first_paint_drops_pending_work_and_cancels_token()
    {
        var ran = false;
        var deferrer = new StartupDeferrer();
        deferrer.QueueUi(_ => ran = true);
        deferrer.QueueBackground(_ => { ran = true; return Task.CompletedTask; });

        var token = deferrer.Token;
        deferrer.Dispose();
        deferrer.MarkFirstPaint();
        deferrer.QueueUi(_ => ran = true);

        Assert.True(token.IsCancellationRequested);
        Assert.False(ran);
    }

    [Fact]
    public async Task Dispose_after_first_paint_cancels_inflight_work()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var deferrer = new StartupDeferrer();

        deferrer.QueueBackground(async ct =>
        {
            started.TrySetResult();
            try { await Task.Delay(Timeout.InfiniteTimeSpan, ct); }
            catch (OperationCanceledException) { cancelled.TrySetResult(); }
        });

        deferrer.MarkFirstPaint();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        deferrer.Dispose();
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void Failing_item_reports_to_handler_and_does_not_block_next_item()
    {
        var errors = new List<Exception>();
        var secondRan = false;
        using var deferrer = new StartupDeferrer(onError: errors.Add);

        deferrer.QueueUi(_ => throw new InvalidOperationException("boom"));
        deferrer.QueueUi(_ => secondRan = true);
        deferrer.MarkFirstPaint();

        Assert.Single(errors);
        Assert.IsType<InvalidOperationException>(errors[0]);
        Assert.True(secondRan);
    }
}
