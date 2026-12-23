using System.IO;
using System.Net;
using System.Net.Http;
using Sentry;

namespace CrashPrivacy;

/// <summary>
/// Sits between the crash report SDK and the network, one for each start of the SDK. Once closed, nothing goes out any more: running requests
/// are cancelled and every other one gets an empty "OK" without being sent, so the SDK neither retries nor keeps the report. Closing is final.
/// </summary>
internal sealed class CrashSendGate
{
    private readonly CancellationTokenSource _closed = new();   // never disposed: Close may come at any time

    public bool IsClosed => _closed.IsCancellationRequested;

    /// <summary>Puts the gate in front of whatever the options send with. Call it last, once everything else in the options is set.</summary>
    public void Attach(SentryOptions options)
    {
        var create = options.CreateHttpMessageHandler;
        options.CreateHttpMessageHandler = () => new Block(this, create?.Invoke() ?? new HttpClientHandler());
    }

    /// <summary>Closes for good, from any thread, before or after <see cref="Attach"/>, as often as you like. It neither waits nor throws: running requests are cancelled on the pool.</summary>
    public void Close() =>
        _closed.CancelAsync().ContinueWith(static t => _ = t.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

    private sealed class Block(CrashSendGate gate, HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (gate.IsClosed) return Dropped(request);
            using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, gate._closed.Token);
            try { return await base.SendAsync(request, either.Token).ConfigureAwait(false); }
            catch (Exception ex) when (WasClosed(ex)) { return Dropped(request); }
        }

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (gate.IsClosed) return Dropped(request);
            using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, gate._closed.Token);
            try { return base.Send(request, either.Token); }
            catch (Exception ex) when (WasClosed(ex)) { return Dropped(request); }
        }

        private bool WasClosed(Exception ex) => gate.IsClosed && ex is OperationCanceledException or HttpRequestException or IOException;

        private static HttpResponseMessage Dropped(HttpRequestMessage request) => new(HttpStatusCode.OK) { RequestMessage = request, Content = new ByteArrayContent([]) };
    }
}
