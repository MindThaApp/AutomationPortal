using AutomationPortal.Core;
using AutomationPortal.Core.Testing;
using Xunit;

namespace AutomationPortal.Core.Tests;

/// <summary>Concurrency and cancellation tests for ShortcutRunner and FilePreview picks.</summary>
public sealed class RunnerConcurrencyTests : IDisposable
{
    private readonly TestHost _host = new TestHost();
    public void Dispose() => _host.Dispose();

    private static Shortcut Make(string name, params string[] actionIds)
    {
        var b = new ShortcutBuilder(name);
        foreach (var id in actionIds) b.Add(id);
        return b.Build();
    }

    [Fact]
    public async Task Runner_cancels_cleanly_when_token_is_already_cancelled()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var result = await _host.Runner.RunAsync(Make("CancelMe", "flow.nothing"), ContentValue.Empty, new RunOptions
        {
            CancellationToken = cts.Token,
            RecordHistory = false,
        });

        Assert.Equal(RunStatus.Cancelled, result.Status);
    }

    [Fact]
    public async Task Runner_runs_multiple_concurrent_shortcuts_without_corrupting_results()
    {
        var shortcut = Make("Concurrent", "flow.nothing");

        var tasks = Enumerable.Range(0, 8)
            .Select(_ => _host.Runner.RunAsync(shortcut, ContentValue.Empty, new RunOptions { RecordHistory = false }))
            .ToArray();

        var results = await Task.WhenAll(tasks);
        Assert.All(results, r => Assert.Equal(RunStatus.Succeeded, r.Status));
    }

    [Fact]
    public void PreviewPicks_TryClaim_allows_only_one_winner_under_contention()
    {
        var id = Guid.NewGuid();
        var picks = new PreviewPicks(id, "hash");
        var winners = 0;

        Parallel.For(0, 16, _ =>
        {
            if (picks.TryClaim(id, "hash")) Interlocked.Increment(ref winners);
        });

        Assert.Equal(1, winners);
    }
}
