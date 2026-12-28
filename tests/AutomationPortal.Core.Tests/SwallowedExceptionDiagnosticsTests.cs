using AutomationPortal.Core;
using AutomationPortal.Core.Testing;
using Xunit;

namespace AutomationPortal.Core.Tests;

public class SwallowedExceptionDiagnosticsTests : IDisposable
{
    private readonly TestHost _host = new TestHost().With(typeof(EngineTests).Assembly);

    public void Dispose() => _host.Dispose();

    private sealed class ThrowingRunHistory(Exception error) : IRunHistory
    {
        public void Add(RunRecord record) => throw error;
        public IReadOnlyList<RunRecord> Query(RunHistoryFilter? filter = null) => Array.Empty<RunRecord>();
        public void Clear() { }
    }

    [Fact]
    public async Task ShortcutRunner_ReportsHistoryAddFailure_WithoutBreakingRun()
    {
        var failure = new IOException("history disk full");
        _host.Services.History = new ThrowingRunHistory(failure);

        var reported = new List<(string Message, Exception? Ex)>();
        void OnError(string message, Exception? ex)
        {
            if (ReferenceEquals(ex, failure))
                reported.Add((message, ex));
        }

        StoreDiagnostics.Error += OnError;
        try
        {
            var b = new ShortcutBuilder("History diagnostic test");
            b.Add("content.text", ("text", "ok"));

            var result = await _host.Runner.RunAsync(b.Build(), ContentValue.Empty, new RunOptions { RecordHistory = true });

            Assert.Equal(RunStatus.Succeeded, result.Status);
            Assert.Single(reported);
            Assert.Same(failure, reported[0].Ex);
            Assert.Contains("history", reported[0].Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            StoreDiagnostics.Error -= OnError;
        }
    }

    [Fact]
    public async Task ReminderStore_ReportsListenerFailure_ViaStoreDiagnostics()
    {
        var root = Path.Combine(Path.GetTempPath(), "automationportal-tests", "rem-diag-" + Guid.NewGuid().ToString("N")[..8]);
        var paths = AutomationPortalPaths.ForRoot(root);
        var failure = new InvalidOperationException("listener boom");
        var reported = new TaskCompletionSource<(string Message, Exception? Ex)>(TaskCreationOptions.RunContinuationsAsynchronously);

        void OnError(string message, Exception? ex)
        {
            if (ReferenceEquals(ex, failure))
                reported.TrySetResult((message, ex));
        }

        StoreDiagnostics.Error += OnError;
        try
        {
            using var store = new ReminderStore(paths);
            store.Due += (_, _) => throw failure;
            store.Schedule(new Reminder { Title = "Due now", When = DateTimeOffset.Now.AddSeconds(-1) });
            store.Start();

            var completed = await Task.WhenAny(reported.Task, Task.Delay(TimeSpan.FromSeconds(5)));
            Assert.Same(reported.Task, completed);
            var (message, ex) = await reported.Task;
            Assert.Same(failure, ex);
            Assert.Contains("reminder listener", message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            StoreDiagnostics.Error -= OnError;
            try { Directory.Delete(root, true); } catch { }
        }
    }
}
