using AutomationPortal.Core;
using AutomationPortal.Core.Testing;
using Xunit;

namespace AutomationPortal.Core.Tests;

public sealed class CountingFlakyAction : ShortcutAction
{
    public static int Calls;
    public static int FailUntil;

    public override ActionDescriptor Descriptor { get; } = new()
    {
        Id = "test.flakyPolicy",
        Title = "Flaky Policy Test",
        Category = ActionCategories.Advanced,
    };

    public override Task<ContentValue> RunAsync(ActionContext ctx)
    {
        Calls++;
        if (Calls <= FailUntil) throw new ActionException($"Attempt {Calls} failed.");
        return Task.FromResult(ContentValue.Text($"ok-on-{Calls}"));
    }
}

public sealed class RetryContextProbeAction : ShortcutAction
{
    public static readonly List<(int Attempt, bool IsRetry, int SeenCount)> Observations = new();

    public override ActionDescriptor Descriptor { get; } = new()
    {
        Id = "test.retryContextProbe",
        Title = "Retry Context Probe",
        Category = ActionCategories.Advanced,
    };

    public override Task<ContentValue> RunAsync(ActionContext ctx)
    {
        var count = ctx.RetryState.TryGetValue("count", out var v) && v is int i ? i : 0;
        count++;
        ctx.RetryState["count"] = count;
        Observations.Add((ctx.Attempt, ctx.IsRetry, count));
        if (ctx.Attempt < 3) throw new ActionException($"Fail attempt {ctx.Attempt}");
        return Task.FromResult(ContentValue.Text($"attempt-{ctx.Attempt}-count-{count}"));
    }
}

public class ErrorPolicyTests : IDisposable
{
    private readonly TestHost _host = new TestHost().With(typeof(ErrorPolicyTests).Assembly);
    public void Dispose() => _host.Dispose();

    [Theory]
    [InlineData(-5, 1)]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(5, 5)]
    [InlineData(10, 10)]
    [InlineData(42, 10)]
    public void ClampRetries_BoundsToSupportedRange(int input, int expected)
    {
        Assert.Equal(expected, ErrorPolicy.ClampRetries(input));
    }

    [Theory]
    [InlineData(-3.0, 0.0)]
    [InlineData(0.0, 0.0)]
    [InlineData(2.5, 2.5)]
    [InlineData(60.0, 60.0)]
    [InlineData(120.0, 60.0)]
    public void ClampDelaySeconds_BoundsToSupportedRange(double input, double expected)
    {
        Assert.Equal(expected, ErrorPolicy.ClampDelaySeconds(input));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void ClampDelaySeconds_NonFiniteFallsBackToDefault(double input)
    {
        Assert.Equal(ErrorPolicy.DefaultRetryDelaySeconds, ErrorPolicy.ClampDelaySeconds(input));
    }

    [Fact]
    public void EffectiveValues_AreZeroUnlessModeIsRetry()
    {
        var stop = new ErrorPolicy { Mode = ErrorMode.Stop, Retries = 5, RetryDelaySeconds = 3 };
        var cont = new ErrorPolicy { Mode = ErrorMode.Continue, Retries = 5, RetryDelaySeconds = 3 };
        Assert.Equal(0, stop.EffectiveRetries);
        Assert.Equal(TimeSpan.Zero, stop.EffectiveRetryDelay);
        Assert.Equal(0, cont.EffectiveRetries);
        Assert.Equal(TimeSpan.Zero, cont.EffectiveRetryDelay);
    }

    [Fact]
    public void EffectiveValues_CapExcessiveRetryPolicy()
    {
        var policy = new ErrorPolicy { Mode = ErrorMode.Retry, Retries = 500, RetryDelaySeconds = 999 };
        Assert.Equal(ErrorPolicy.MaxRetries, policy.EffectiveRetries);
        Assert.Equal(TimeSpan.FromSeconds(ErrorPolicy.MaxRetryDelaySeconds), policy.EffectiveRetryDelay);
    }

    [Fact]
    public void EffectiveRetries_AllowsZeroForExplicitNoExtraAttempts()
    {
        var policy = new ErrorPolicy { Mode = ErrorMode.Retry, Retries = 0, RetryDelaySeconds = 0 };
        Assert.Equal(0, policy.EffectiveRetries);
    }

    [Fact]
    public void JsonRoundTrip_PreservesCustomRetriesAndDelay()
    {
        var original = new ShortcutBuilder("RetryRoundTrip")
            .Also(b => b.Add(ActionInstance.Create("content.text", ("text", "hi")).OnErrorRetry(4, 2.5)))
            .Build();
        var json = AutomationPortalJson.Serialize(original);
        var loaded = AutomationPortalJson.Deserialize<Shortcut>(json)!;
        var policy = loaded.Actions[0].OnError;
        Assert.Equal(ErrorMode.Retry, policy.Mode);
        Assert.Equal(4, policy.Retries);
        Assert.Equal(2.5, policy.RetryDelaySeconds);
    }

    [Fact]
    public async Task Runner_RetriesCustomCountAndRecovers()
    {
        CountingFlakyAction.Calls = 0;
        CountingFlakyAction.FailUntil = 4;
        var shortcut = new ShortcutBuilder("CustomRetry")
            .Also(b => b.Add(ActionInstance.Create("test.flakyPolicy").OnErrorRetry(retries: 4, delaySeconds: 0)))
            .Build();
        var result = await _host.Runner.RunAsync(shortcut, ContentValue.Empty, new RunOptions { Source = RunSource.Editor });
        Assert.Equal(RunStatus.Succeeded, result.Status);
        Assert.Equal("ok-on-5", result.Output.AsText());
        Assert.Equal(5, CountingFlakyAction.Calls);
    }

    [Fact]
    public async Task Runner_CapsExcessiveRetriesAtMaxRetries()
    {
        CountingFlakyAction.Calls = 0;
        CountingFlakyAction.FailUntil = 100;
        var shortcut = new ShortcutBuilder("CappedRetry")
            .Also(b => b.Add(ActionInstance.Create("test.flakyPolicy").OnErrorRetry(retries: 99, delaySeconds: 0)))
            .Build();
        var result = await _host.Runner.RunAsync(shortcut, ContentValue.Empty, new RunOptions { Source = RunSource.Editor });
        Assert.Equal(RunStatus.Failed, result.Status);
        Assert.Equal(1 + ErrorPolicy.MaxRetries, CountingFlakyAction.Calls);
    }

    [Fact]
    public async Task Runner_CancelsDuringRetryDelay()
    {
        CountingFlakyAction.Calls = 0;
        CountingFlakyAction.FailUntil = 5;
        var shortcut = new ShortcutBuilder("CancelDelay")
            .Also(b => b.Add(ActionInstance.Create("test.flakyPolicy").OnErrorRetry(retries: 3, delaySeconds: 30)))
            .Build();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
        var result = await _host.Runner.RunAsync(shortcut, ContentValue.Empty, new RunOptions { Source = RunSource.Editor, CancellationToken = cts.Token });
        Assert.Equal(RunStatus.Cancelled, result.Status);
        Assert.Equal(1, CountingFlakyAction.Calls);
    }

    [Fact]
    public async Task Runner_PassesAttemptAndSharedRetryStatePerStepExecution()
    {
        RetryContextProbeAction.Observations.Clear();
        var shortcut = new ShortcutBuilder("ProbeRetryContext")
            .Also(b => b.Add(ActionInstance.Create("test.retryContextProbe").OnErrorRetry(retries: 2, delaySeconds: 0)))
            .Build();

        var first = await _host.Runner.RunAsync(shortcut, ContentValue.Empty, new RunOptions { Source = RunSource.Editor });
        Assert.Equal(RunStatus.Succeeded, first.Status);
        Assert.Equal("attempt-3-count-3", first.Output.AsText());
        Assert.Equal(new[] { (1, false, 1), (2, true, 2), (3, true, 3) }, RetryContextProbeAction.Observations);

        RetryContextProbeAction.Observations.Clear();
        var second = await _host.Runner.RunAsync(shortcut, ContentValue.Empty, new RunOptions { Source = RunSource.Editor });
        Assert.Equal(RunStatus.Succeeded, second.Status);
        Assert.Equal(new[] { (1, false, 1), (2, true, 2), (3, true, 3) }, RetryContextProbeAction.Observations);
    }
}
