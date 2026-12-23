using System.Net;
using AutomationPortal.App.Startup;
using Sentry;
using Xunit;

namespace AutomationPortal.App.Tests;

/// <summary>
/// The crash report switch with real requests: the app's own options and the library's own network handler, sending to a listener on
/// this PC. The address and its key are made up, and nothing leaves the PC.
/// </summary>
[Collection(SentrySdkCollection.Name)]
public sealed class CrashReportingOverTheNetworkTests
{
    private const int Waiting = 4;

    // Long enough for a request that should not exist to show up on this PC.
    private static readonly TimeSpan Quiet = TimeSpan.FromSeconds(1);

    [Fact]
    public async Task With_reports_on_a_report_arrives()
    {
        await using var listener = new LoopbackListener();
        using var reporter = Reporter(listener);
        await SwitchOn(reporter);

        Capture(reporter, "qzmark-on");
        await listener.WaitForArrived(1);

        var request = Assert.Single(listener.Arrived);
        Assert.StartsWith("POST /api/1/envelope/ ", request.RequestLine);   // sent straight to the listener, not as to a proxy
        Assert.Contains("qzmark-on", request.Body);   // the marker gets through the redaction
        await AssertNothingMore(listener, 1);
    }

    [Fact]
    public async Task Switched_off_nothing_more_arrives_and_on_again_only_new_reports_do()
    {
        await using var listener = new LoopbackListener();
        using var reporter = Reporter(listener);
        await SwitchOn(reporter);
        listener.Hold();
        Capture(reporter, "qzmark-onway");
        await listener.WaitForArrived(1);
        for (var i = 0; i < Waiting; i++) Capture(reporter, "qzmark-waiting-" + i);

        reporter.Update(false);
        await listener.WaitForBrokenOff(1);
        await Ready(reporter);   // the library is closed now, and closing it sends what waits

        Assert.False(reporter.IsRunning);
        Capture(reporter, "qzmark-off");
        SentrySdk.CaptureException(new InvalidOperationException("qzmark-off-direct"));
        Assert.Equal(1, listener.Begun);
        listener.Release();

        await SwitchOn(reporter);
        Capture(reporter, "qzmark-again");
        await listener.WaitForArrived(2);

        await AssertNothingMore(listener, 2);
        Assert.Contains("qzmark-onway", listener.Arrived[0].Body);
        Assert.Contains("qzmark-again", listener.Arrived[1].Body);
        Assert.DoesNotContain(listener.Arrived, r => r.Body.Contains("qzmark-waiting") || r.Body.Contains("qzmark-off"));
        Assert.Equal(1, listener.BrokenOff);
    }

    [Fact]
    public async Task At_a_normal_exit_a_report_that_waits_still_arrives()
    {
        await using var listener = new LoopbackListener();
        using var reporter = Reporter(listener);
        await SwitchOn(reporter);
        listener.Hold();
        Capture(reporter, "qzmark-first");
        await listener.WaitForArrived(1);
        Capture(reporter, "qzmark-last");

        var exit = Task.Run(reporter.Dispose);
        // The library counts as off as soon as it starts to close; only then is the answer given.
        for (var i = 0; i < 1000 && SentrySdk.IsEnabled; i++) await Task.Delay(5);
        Assert.False(SentrySdk.IsEnabled);
        Assert.Single(listener.Arrived);
        listener.Release();
        await exit.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Equal(2, listener.Arrived.Count);   // already there when the exit is over
        Assert.Contains("qzmark-last", listener.Arrived[1].Body);
        Assert.Equal(new[] { "arrived 1", "released", "answered 1", "arrived 2", "answered 2" }, listener.Log);
        await AssertNothingMore(listener, 2);
    }

    /// <summary>The app's reporter with its own options; only where they send to is changed.</summary>
    private static CrashReporting Reporter(LoopbackListener listener)
    {
        Assert.True(CrashReporting.IsAvailable);
        return new CrashReporting(blocked: false, options =>
        {
            options.Dsn = $"http://0123456789abcdef0123456789abcdef@127.0.0.1:{listener.Port}/1";
            // Throwing here keeps the library from starting, so it never runs with any address but one on this PC.
            Assert.True(new Uri(options.Dsn).IsLoopback, "The address is not on this PC.");
            options.DisableFileWrite = true;
            options.HttpProxy = new NoProxy();
            // The library's own way to the network: no handler or transport of the test.
            Assert.Null(options.CreateHttpMessageHandler);
            Assert.Null(options.Transport);
        });
    }

    private static async Task SwitchOn(CrashReporting reporter)
    {
        reporter.Update(true);
        await Ready(reporter);
        Assert.True(reporter.IsRunning);
    }

    private static Task Ready(CrashReporting reporter) => reporter.WhenReadyAsync().WaitAsync(TimeSpan.FromSeconds(20));

    private static void Capture(CrashReporting reporter, string marker) =>
        reporter.CaptureCrash(new InvalidOperationException(marker), "test", handled: true);

    private static async Task AssertNothingMore(LoopbackListener listener, int requests)
    {
        await Task.Delay(Quiet);
        Assert.Equal(requests, listener.Begun);
        Assert.Equal(requests, listener.Arrived.Count);
        Assert.Empty(listener.Errors);
    }

    // Says of every address that it is reached directly, so that a proxy set up on the PC has no part in this.
    private sealed class NoProxy : IWebProxy
    {
        public ICredentials? Credentials { get; set; }

        public Uri GetProxy(Uri destination) => destination;

        public bool IsBypassed(Uri host) => true;
    }
}
