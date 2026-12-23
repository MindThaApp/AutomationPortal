using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace AutomationPortal.TestSupport;

/// <summary>
/// Every refusal of the guard (RealDataGuard in Core) in this run. Code that carries on after any error would hide one, so
/// <see cref="GuardedTestFramework"/> fails the run when there was one that no test expected. A test that expects a refusal checks it with
/// <see cref="Throws{T}(Func{object})"/> or <see cref="ThrowsAsync{T}"/>, which don't count. Refusals in programs a test starts aren't seen here.
/// </summary>
internal sealed class Refusals
{
    /// <summary>The same name as RealDataGuard.RefusedSlot; not every test project references Core.</summary>
    internal const string Slot = "AutomationPortal.RealDataRefused";

    private const int MostKept = 20;

    internal static readonly Refusals OfThisRun = new();

    /// <summary>One expected use. A timer or task started inside it keeps a reference, so it is switched off at the end.</summary>
    private sealed class Expectation { internal volatile bool Open = true; }

    private static readonly AsyncLocal<Expectation?> Expecting = new();

    private readonly object _gate = new();
    private readonly List<string> _kept = new();
    private int _unexpected, _expected;

    internal int Unexpected { get { lock (_gate) return _unexpected; } }
    internal int Expected { get { lock (_gate) return _expected; } }

    internal static void Watch() => AppDomain.CurrentDomain.SetData(Slot, new Action<string>(OfThisRun.Add));

    internal void Add(string what)
    {
        lock (_gate)
        {
            if (Expecting.Value is { Open: true }) { _expected++; return; }
            _unexpected++;
            if (_kept.Count < MostKept) _kept.Add(what + Environment.NewLine + Environment.StackTrace);
        }
    }

    /// <summary>What to report at the end of the run, or null when every refusal was expected.</summary>
    internal string? Problem()
    {
        lock (_gate)
        {
            if (_unexpected == 0) return null;
            return $"{_unexpected} use(s) of the user's own data were refused in this run and no test expected it. The code under test needs a temp folder or a stand-in. "
                + $"The first {_kept.Count}:{Environment.NewLine}{string.Join(Environment.NewLine + Environment.NewLine, _kept)}";
        }
    }

    internal static T Throws<T>(Func<object?> use) where T : Exception
    {
        var expected = Expecting.Value = new Expectation();
        try { return Assert.Throws<T>(use); }
        finally { expected.Open = false; Expecting.Value = null; }
    }

    internal static async Task<T> ThrowsAsync<T>(Func<Task> use) where T : Exception
    {
        var expected = Expecting.Value = new Expectation();   // an async method's own change: the caller never sees it
        try { return await Assert.ThrowsAsync<T>(use); }
        finally { expected.Open = false; }
    }
}

/// <summary>The normal xunit run, with one failure added at its end when <see cref="Refusals"/> holds one that no test expected.</summary>
public sealed class GuardedTestFramework : XunitTestFramework
{
    public GuardedTestFramework(IMessageSink messageSink) : base(messageSink) { }

    /// <summary>False would mean that xunit fell back to its own framework and refusals go unreported.</summary>
    internal static bool IsRunning { get; private set; }

    protected override ITestFrameworkExecutor CreateExecutor(AssemblyName assemblyName) =>
        new Executor(assemblyName, SourceInformationProvider, DiagnosticMessageSink);

    private sealed class Executor : XunitTestFrameworkExecutor
    {
        public Executor(AssemblyName assemblyName, ISourceInformationProvider source, IMessageSink diagnostics) : base(assemblyName, source, diagnostics) { }

        protected override async void RunTestCases(IEnumerable<IXunitTestCase> testCases, IMessageSink executionMessageSink, ITestFrameworkExecutionOptions executionOptions)
        {
            using var runner = new Runner(TestAssembly, testCases, DiagnosticMessageSink, executionMessageSink, executionOptions);
            await runner.RunAsync();
        }
    }

    private sealed class Runner : XunitTestAssemblyRunner
    {
        public Runner(ITestAssembly testAssembly, IEnumerable<IXunitTestCase> testCases, IMessageSink diagnostics, IMessageSink execution, ITestFrameworkExecutionOptions options)
            : base(testAssembly, testCases, diagnostics, execution, options) { }

        protected override async Task<RunSummary> RunTestCollectionsAsync(IMessageBus messageBus, CancellationTokenSource cancellationTokenSource)
        {
            IsRunning = true;
            var summary = await base.RunTestCollectionsAsync(messageBus, cancellationTokenSource);
            if (Refusals.OfThisRun.Problem() is { } problem)
            {
                // Reported on one test only: the shared one when it is part of this run, else the first.
                var on = TestCases.FirstOrDefault(c => c.TestMethod.TestClass.Class.Name == typeof(TestDataRootTests).FullName) ?? TestCases.First();
                messageBus.QueueMessage(new TestAssemblyCleanupFailure(new ITestCase[] { on }, TestAssembly, new InvalidOperationException(problem)));
                summary.Failed++;
            }
            return summary;
        }
    }
}
