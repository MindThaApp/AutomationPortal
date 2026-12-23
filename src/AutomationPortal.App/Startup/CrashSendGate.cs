using System.IO;
using System.Net;
using System.Net.Http;

namespace AutomationPortal.App.Startup;

/// <summary>
/// Sits between the crash report SDK and the network. Once closed, nothing goes out any more: running requests are cancelled and every
/// other one gets an empty "OK" without being sent, so the SDK neither retries nor keeps the report. Closing is final.
/// </summary>
internal sealed class CrashSendGate(HttpMessageHandler inner) : DelegatingHandler(inner)
{
    private readonly CancellationTokenSource _closed = new();   // never disposed: Close may come at any time

    public void Close() => _closed.Cancel();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (_closed.IsCancellationRequested) return Dropped(request);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _closed.Token);
        try { return await base.SendAsync(request, either.Token).ConfigureAwait(false); }
        catch (Exception ex) when (WasClosed(ex)) { return Dropped(request); }
    }

    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (_closed.IsCancellationRequested) return Dropped(request);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _closed.Token);
        try { return base.Send(request, either.Token); }
        catch (Exception ex) when (WasClosed(ex)) { return Dropped(request); }
    }

    private bool WasClosed(Exception ex) => _closed.IsCancellationRequested && ex is OperationCanceledException or HttpRequestException or IOException;

    private static HttpResponseMessage Dropped(HttpRequestMessage request) => new(HttpStatusCode.OK) { RequestMessage = request, Content = new ByteArrayContent([]) };
}
