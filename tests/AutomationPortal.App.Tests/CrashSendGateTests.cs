using System.Net;
using System.Net.Http;
using AutomationPortal.App.Startup;
using Xunit;

namespace AutomationPortal.App.Tests;

/// <summary>The block between the crash report SDK and the network, on its own. Nothing here reaches a network.</summary>
public class CrashSendGateTests
{
    private const string Address = "https://example.invalid/report";

    [Fact]
    public async Task Open_it_passes_requests_and_answers_through()
    {
        var inner = new FakeSender(HttpStatusCode.Accepted);
        using var client = new HttpClient(new CrashSendGate(inner));
        using var answer = await client.PostAsync(Address, new StringContent("x"));
        Assert.Equal(HttpStatusCode.Accepted, answer.StatusCode);
        Assert.Equal(1, inner.Started);
    }

    [Fact]
    public async Task Closed_it_answers_ok_without_sending()
    {
        var inner = new FakeSender();
        var gate = new CrashSendGate(inner);
        using var client = new HttpClient(gate);
        gate.Close();
        gate.Close();   // twice is fine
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
        var gate = new CrashSendGate(inner);
        using var client = new HttpClient(gate);
        var running = client.PostAsync(Address, new StringContent("x"));
        await inner.WaitForStarted(1);
        gate.Close();
        using var answer = await running.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.Equal(1, inner.Cancelled);
    }

    [Fact]
    public async Task The_callers_own_cancel_is_still_a_cancel()
    {
        var inner = new FakeSender { Hold = true };
        using var client = new HttpClient(new CrashSendGate(inner));
        using var cts = new CancellationTokenSource();
        var running = client.PostAsync(Address, new StringContent("x"), cts.Token);
        await inner.WaitForStarted(1);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running.WaitAsync(TimeSpan.FromSeconds(10)));
    }
}
