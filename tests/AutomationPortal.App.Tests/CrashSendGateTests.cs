using System.IO;
using System.Net;
using System.Net.Http;
using CrashPrivacy;
using Sentry;
using Sentry.Extensibility;
using Sentry.Protocol.Envelopes;
using Xunit;

namespace AutomationPortal.App.Tests;

/// <summary>Switching reports off: nothing leaves any more, on a network slow enough that reports are still waiting. Nothing real is sent.</summary>
[Collection(SentrySdkCollection.Name)]
public class CrashSendGateTests
{
    private const string Dsn = "https://00000000000000000000000000000000@localhost/1";
    private const int Reports = 6;

    /// <summary>Why the gate is needed: this is what closing the library does by itself.</summary>
    [Fact]
    public void Without_the_gate_closed_the_library_sends_what_waits_when_it_closes()
    {
        var network = new SlowNetwork(TimeSpan.FromMilliseconds(100));
        using (Start(network, out _))
        {
            CaptureAll();
        }

        Assert.Equal(Reports, network.Arrived);
    }

    [Fact]
    public async Task A_closed_gate_lets_nothing_through_not_even_what_waits_or_is_on_its_way()
    {
        var network = new SlowNetwork(TimeSpan.FromSeconds(60));
        using (Start(network, out var gate))
        {
            CaptureAll();
            await network.FirstCall.WaitAsync(TimeSpan.FromSeconds(10));
            gate.Close();
        }

        await Task.Delay(TimeSpan.FromSeconds(1));
        Assert.Equal(1, network.Calls);
        Assert.Equal(0, network.Arrived);
    }

    [Fact]
    public async Task Reports_made_after_the_gate_closed_do_not_go_while_the_library_still_runs()
    {
        var network = new SlowNetwork(TimeSpan.Zero);
        using (Start(network, out var gate))
        {
            CaptureAll();
            await FlushAsync();
            Assert.Equal(Reports, network.Arrived);

            gate.Close();
            gate.Close();
            CaptureAll();
            SentrySdk.CaptureFeedback(new SentryFeedback("typed"));
            await FlushAsync();
        }

        Assert.True(network.Calls == Reports, $"{network.Calls} calls");
    }

    [Fact]
    public async Task Switching_on_again_starts_with_a_new_gate_and_sends_only_new_reports()
    {
        var before = new SlowNetwork(TimeSpan.FromSeconds(60));
        using (Start(before, out var gate))
        {
            CaptureAll();
            gate.Close();
        }

        var after = new SlowNetwork(TimeSpan.Zero);
        using (Start(after, out var second))
        {
            Assert.False(second.IsClosed);
            SentrySdk.CaptureException(new IOException("new"));
            await FlushAsync();
        }

        Assert.Equal(0, before.Arrived);
        Assert.Equal(1, after.Arrived);
    }

    [Fact]
    public async Task With_a_cache_folder_nothing_goes_either()
    {
        var folder = Directory.CreateTempSubdirectory("send-gate-");
        try
        {
            var network = new SlowNetwork(TimeSpan.FromSeconds(60));
            using (Start(network, out var gate, o => CacheIn(o, folder)))
            {
                CaptureAll();
                await network.FirstCall.WaitAsync(TimeSpan.FromSeconds(10));
                gate.Close();
            }

            await Task.Delay(TimeSpan.FromSeconds(1));
            Assert.Equal(0, network.Arrived);
        }
        finally
        {
            folder.Delete(recursive: true); // made by this test just above
        }
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 1 + Reports)]
    public async Task A_transport_the_app_set_is_behind_the_gate_too(bool close, int expected)
    {
        var transport = new CountingTransport();
        var gate = new CrashSendGate();
        using (SentrySdk.Init(o =>
        {
            Basics(o);
            o.Transport = transport;
            gate.Attach(o);
        }))
        {
            SentrySdk.CaptureException(new IOException("before"));
            await FlushAsync();
            Assert.Equal(1, transport.Sent);

            if (close)
            {
                gate.Close();
            }

            CaptureAll();
        }

        Assert.Equal(expected, transport.Sent);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_gate_stops_a_call_itself_waiting_or_not(bool synchronous)
    {
        var network = new SlowNetwork(TimeSpan.FromSeconds(20));
        var options = new SentryOptions { CreateHttpMessageHandler = () => network };
        var gate = new CrashSendGate();
        gate.Attach(options);
        using var client = new HttpClient(options.CreateHttpMessageHandler!());

        var onItsWay = Task.Run(Call);
        await network.FirstCall.WaitAsync(TimeSpan.FromSeconds(10));
        gate.Close();
        Assert.Equal(HttpStatusCode.OK, await onItsWay.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(HttpStatusCode.OK, await Call());
        Assert.Equal(1, network.Calls);
        Assert.Equal(0, network.Arrived);

        async Task<HttpStatusCode> Call()
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://localhost/") { Content = new StringContent("report") };
            using var response = synchronous ? client.Send(request) : await client.SendAsync(request);
            return response.StatusCode;
        }
    }

    [Fact]
    public async Task While_the_gate_is_open_a_network_error_stays_an_error()
    {
        var options = new SentryOptions { CreateHttpMessageHandler = () => new FailingNetwork() };
        new CrashSendGate().Attach(options);
        using var client = new HttpClient(options.CreateHttpMessageHandler!());

        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("https://localhost/"));
        Assert.Throws<HttpRequestException>(() => client.Send(new HttpRequestMessage(HttpMethod.Get, "https://localhost/")));

        var failing = new SentryOptions { Transport = new WaitingTransport(fails: true) };
        new CrashSendGate().Attach(failing);
        using var report = Envelope.FromEvent(new SentryEvent());
        await Assert.ThrowsAsync<HttpRequestException>(() => failing.Transport!.SendEnvelopeAsync(report));
    }

    [Fact]
    public async Task A_transport_that_is_sending_is_broken_off_without_an_error()
    {
        var inner = new WaitingTransport(fails: false);
        var options = new SentryOptions { Transport = inner };
        var gate = new CrashSendGate();
        gate.Attach(options);
        using var report = Envelope.FromEvent(new SentryEvent());

        var sending = options.Transport!.SendEnvelopeAsync(report);
        Assert.True(inner.Started);
        gate.Close();
        await sending.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task A_gate_closed_before_the_library_starts_sends_nothing_not_even_old_reports_from_the_cache_folder()
    {
        var folder = Directory.CreateTempSubdirectory("send-gate-");
        try
        {
            // Reports that could not go stay in the folder.
            using (SentrySdk.Init(o =>
            {
                Basics(o);
                CacheIn(o, folder);
                o.CreateHttpMessageHandler = () => new FailingNetwork();
            }))
            {
                CaptureAll();
                await FlushAsync();
            }

            Assert.NotEmpty(Directory.GetFiles(folder.FullName, "*.envelope", SearchOption.AllDirectories));

            var network = new SlowNetwork(TimeSpan.Zero);
            var gate = new CrashSendGate();
            gate.Close();
            using (Start(network, gate, o =>
            {
                CacheIn(o, folder);
                o.InitCacheFlushTimeout = TimeSpan.FromSeconds(5);
            }))
            {
                CaptureAll();
                await FlushAsync();
            }

            Assert.Equal(0, network.Calls);
        }
        finally
        {
            folder.Delete(recursive: true); // made by this test just above
        }
    }

    [Fact]
    public async Task Closing_does_not_wait_for_or_fail_on_code_that_is_told_to_stop()
    {
        var told = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var network = new StubbornNetwork(() =>
        {
            told.TrySetResult(Thread.CurrentThread.IsThreadPoolThread);
            release.Wait(TimeSpan.FromSeconds(10));
            throw new InvalidOperationException("stubborn");
        });
        var options = new SentryOptions { CreateHttpMessageHandler = () => network };
        var gate = new CrashSendGate();
        gate.Attach(options);
        var client = new HttpClient(options.CreateHttpMessageHandler!());
        var sending = client.GetAsync("https://localhost/");

        // On a thread of its own, where a wait can't hide.
        var closing = Task.Factory.StartNew(gate.Close, TaskCreationOptions.LongRunning);
        await closing.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(await told.Task.WaitAsync(TimeSpan.FromSeconds(5)), "told on a thread of the pool, which can be busy");
        release.Set();

        Assert.Equal(HttpStatusCode.OK, (await sending.WaitAsync(TimeSpan.FromSeconds(10))).StatusCode);
        client.Dispose();
        gate.Close();
    }

    [Fact]
    public void Closing_after_the_library_closed_is_harmless()
    {
        CrashSendGate gate;
        using (Start(new SlowNetwork(TimeSpan.Zero), out gate))
        {
            SentrySdk.CaptureException(new IOException("report"));
        }

        gate.Close();
        Assert.True(gate.IsClosed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_proxy_and_decompression_settings_still_count(bool handlerOfTheApp)
    {
        var proxy = new WebProxy("http://localhost:1");
        var options = new SentryOptions { HttpProxy = proxy, DecompressionMethods = DecompressionMethods.Brotli };
        if (handlerOfTheApp)
        {
            options.CreateHttpMessageHandler = () => new HttpClientHandler();
        }

        new CrashSendGate().Attach(options);

        using var handler = Assert.IsAssignableFrom<DelegatingHandler>(options.CreateHttpMessageHandler!());
        var inner = Assert.IsType<HttpClientHandler>(handler.InnerHandler);
        Assert.Same(proxy, inner.Proxy);
        Assert.True(inner.UseProxy);
        Assert.Equal(DecompressionMethods.Brotli, inner.AutomaticDecompression);
    }

    /// <summary>A client that sends the way the SDK does: through what the options hold after the gate was attached.</summary>
    private static HttpClient Client(CrashSendGate gate, HttpMessageHandler inner)
    {
        var options = new SentryOptions { CreateHttpMessageHandler = () => inner };
        gate.Attach(options);
        return new HttpClient(options.CreateHttpMessageHandler!());
    }

    [Fact]
    public async Task Open_it_passes_requests_and_answers_through()
    {
        var inner = new FakeSender(HttpStatusCode.Accepted);
        var gate = new CrashSendGate();
        using var client = Client(gate, inner);
        Assert.False(gate.IsClosed);
        using var answer = await client.PostAsync("https://example.invalid/report", new StringContent("x"));
        Assert.Equal(HttpStatusCode.Accepted, answer.StatusCode);
        Assert.Equal(1, inner.Started);
    }

    [Fact]
    public async Task The_callers_own_cancel_is_still_a_cancel()
    {
        var inner = new FakeSender { Hold = true };
        using var client = Client(new CrashSendGate(), inner);
        using var cts = new CancellationTokenSource();
        var running = client.PostAsync("https://example.invalid/report", new StringContent("x"), cts.Token);
        await inner.WaitForStarted(1);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    private static IDisposable Start(SlowNetwork network, out CrashSendGate gate, Action<SentryOptions>? more = null)
    {
        var own = new CrashSendGate();
        gate = own;
        return Start(network, own, more);
    }

    private static IDisposable Start(SlowNetwork network, CrashSendGate gate, Action<SentryOptions>? more = null) =>
        SentrySdk.Init(o =>
        {
            Basics(o);
            o.CreateHttpMessageHandler = () => network;
            more?.Invoke(o);
            gate.Attach(o);
        });

    private static void Basics(SentryOptions o)
    {
        o.Dsn = Dsn;
        o.DisableFileWrite = true;   // only a test with a cache folder of its own lets the library write
        o.IsGlobalModeEnabled = true;
        o.AutoSessionTracking = false;
        o.ShutdownTimeout = TimeSpan.FromSeconds(10);
    }

    private static void CacheIn(SentryOptions o, DirectoryInfo folder)
    {
        o.CacheDirectoryPath = folder.FullName;
        o.DisableFileWrite = false;
    }

    // Away from the library's sending thread: code that goes on there keeps the library from sending when it closes.
    private static Task FlushAsync() => Task.Run(() => SentrySdk.Flush(TimeSpan.FromSeconds(10)));

    private static void CaptureAll()
    {
        for (var i = 0; i < Reports; i++)
        {
            SentrySdk.CaptureException(new IOException($"report {i}"));
        }
    }

    // A report has arrived when the wait is over; a call that is cancelled before that never does.
    private sealed class SlowNetwork(TimeSpan delay) : HttpMessageHandler
    {
        private readonly TaskCompletionSource _first = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _calls;
        private int _arrived;

        public Task FirstCall => _first.Task;

        public int Calls => Volatile.Read(ref _calls);

        public int Arrived => Volatile.Read(ref _arrived);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            _first.TrySetResult();
            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            Interlocked.Increment(ref _arrived);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
        }

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) =>
            SendAsync(request, cancellationToken).GetAwaiter().GetResult();
    }

    private sealed class FailingNetwork : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("no network");

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("no network");
    }

    private sealed class StubbornNetwork(Action whenTold) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            // Told in reverse order: the wait below ends only after this one.
            var ended = new TaskCompletionSource();
            using var first = cancellationToken.Register(() => ended.TrySetCanceled(cancellationToken));
            using var last = cancellationToken.Register(whenTold);
            await ended.Task.ConfigureAwait(false);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    private sealed class WaitingTransport(bool fails) : ITransport
    {
        public bool Started { get; private set; }

        public Task SendEnvelopeAsync(Envelope envelope, CancellationToken cancellationToken = default)
        {
            Started = true;
            return fails ? Task.FromException(new HttpRequestException("no network")) : Task.Delay(Timeout.Infinite, cancellationToken);
        }
    }

    private sealed class CountingTransport : ITransport
    {
        private int _sent;

        public int Sent => Volatile.Read(ref _sent);

        public Task SendEnvelopeAsync(Envelope envelope, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _sent);
            return Task.CompletedTask;
        }
    }
}
