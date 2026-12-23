using System.Net;
using System.Net.Http;
using CrashPrivacy;
using Sentry;
using Xunit;

namespace AutomationPortal.App.Tests;

/// <summary>The block between the crash report SDK and the network, on its own. Nothing here reaches a network.</summary>
public class CrashSendGateTests
{
    private const string Address = "https://example.invalid/report";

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
        using var answer = await client.PostAsync(Address, new StringContent("x"));
        Assert.Equal(HttpStatusCode.Accepted, answer.StatusCode);
        Assert.Equal(1, inner.Started);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Closed_before_or_after_attaching_it_answers_ok_without_sending(bool before)
    {
        var inner = new FakeSender();
        var gate = new CrashSendGate();
        if (before) gate.Close();
        using var client = Client(gate, inner);
        gate.Close();
        gate.Close();   // again is fine
        Assert.True(gate.IsClosed);
        using var answer = await client.PostAsync(Address, new StringContent("x"));
        using var sync = client.Send(new HttpRequestMessage(HttpMethod.Post, Address));
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.Equal("", await answer.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, sync.StatusCode);
        Assert.Equal(0, inner.Started);
    }

    [Fact]
    public async Task Closing_cancels_a_running_request()
    {
        var inner = new FakeSender { Hold = true };
        var gate = new CrashSendGate();
        using var client = Client(gate, inner);
        var running = client.PostAsync(Address, new StringContent("x"));
        await inner.WaitForStarted(1);
        gate.Close();
        using var answer = await running.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.Equal(1, inner.Cancelled);
    }

    [Fact]
    public async Task Closing_neither_waits_for_a_running_request_nor_throws_its_errors()
    {
        var gate = new CrashSendGate();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var inner = new OnCancel(() => { entered.Set(); release.Wait(TimeSpan.FromSeconds(60)); throw new InvalidOperationException("from a callback"); });
        using var client = Client(gate, inner);
        var running = client.PostAsync(Address, new StringContent("x"));
        try
        {
            await Task.Run(gate.Close).WaitAsync(TimeSpan.FromSeconds(10));   // the callback is still held, so waiting for it would time out
            Assert.True(gate.IsClosed);
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
        }
        finally { release.Set(); }
        using var answer = await running.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
    }

    /// <summary>Holds each request until it is cancelled, and does something first when that happens.</summary>
    private sealed class OnCancel(Action cancelled) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var end = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var held = cancellationToken.UnsafeRegister(_ => { try { cancelled(); } finally { end.TrySetCanceled(cancellationToken); } }, null);
            return await end.Task;
        }
    }

    [Fact]
    public async Task The_callers_own_cancel_is_still_a_cancel()
    {
        var inner = new FakeSender { Hold = true };
        using var client = Client(new CrashSendGate(), inner);
        using var cts = new CancellationTokenSource();
        var running = client.PostAsync(Address, new StringContent("x"), cts.Token);
        await inner.WaitForStarted(1);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running.WaitAsync(TimeSpan.FromSeconds(10)));
    }
}
