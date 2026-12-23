using System.Net;
using System.Net.Http;

namespace AutomationPortal.App.Tests;

/// <summary>Stands in for the network: counts requests and answers them, or holds them until they are cancelled.</summary>
internal sealed class FakeSender(HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
{
    private int _started, _cancelled;

    public int Started => Volatile.Read(ref _started);
    public int Cancelled => Volatile.Read(ref _cancelled);
    /// <summary>Requests never finish by themselves.</summary>
    public bool Hold { get; init; }
    /// <summary>How long an answer takes.</summary>
    public TimeSpan Delay { get; init; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _started);
        try
        {
            if (Hold || Delay > TimeSpan.Zero) await Task.Delay(Hold ? Timeout.InfiniteTimeSpan : Delay, cancellationToken);
        }
        catch (OperationCanceledException) { Interlocked.Increment(ref _cancelled); throw; }
        return new HttpResponseMessage(status) { RequestMessage = request, Content = new StringContent("{}") };
    }

    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) =>
        SendAsync(request, cancellationToken).GetAwaiter().GetResult();

    public async Task WaitForStarted(int count)
    {
        for (var i = 0; i < 500 && Started < count; i++) await Task.Delay(20);
        Xunit.Assert.True(Started >= count, $"{Started} of {count} requests started");
    }
}
