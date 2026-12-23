using System.Net;
using Sentry;
using Sentry.Extensibility;
using Sentry.Protocol.Envelopes;

namespace CrashPrivacy;

/// <summary>
/// The last door before the network. Closing the reporting library first sends what still waits in its queue, and no callback is asked
/// about those reports again; so a user who switches reports off would still send them. Close this gate first: from then on nothing
/// more is handed to the network, not what waits and not what comes later, and what is being sent is broken off. Bytes already handed
/// over can't be called back.
/// <para>
/// One gate belongs to one start of the library, with options of its own, and stays closed. Create it before the library starts, so that
/// it can be closed at any moment: with a cache folder the library may send old reports while it starts. Switching reports on again
/// starts the library with a new gate.
/// </para>
/// <para>
/// Everything the library sends goes through it, typed feedback too: feedback that still waits is dropped as well. Don't close it when
/// the app just ends: then what waits should go. Not covered: a background worker of its own that an app gives the library.
/// </para>
/// <para>
/// The order when the user switches reports off: close the gate, close the library, delete the reports kept on disk (the library's cache
/// folder too: reports can stay in it and would go at the next start), then save the choice. When saving fails, reports stay off for this
/// run and the user is told.
/// </para>
/// </summary>
internal sealed class CrashSendGate
{
    // Breaks off what is being sent. Never disposed: a late report may still ask it.
    private readonly CancellationTokenSource _stop = new();
    private int _closed;

    public bool IsClosed => Volatile.Read(ref _closed) != 0;

    /// <summary>
    /// Puts the gate in front of the network. Call it last in the set-up of the options: a transport or message handler the app sets
    /// after it would go round it.
    /// </summary>
    public void Attach(SentryOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var createHandler = options.CreateHttpMessageHandler;
        options.CreateHttpMessageHandler = () => new Handler(this, WithSettings(createHandler?.Invoke() ?? new HttpClientHandler(), options));

        if (options.Transport is { } transport)
        {
            options.Transport = new Transport(this, transport);
        }
    }

    /// <summary>
    /// Nothing more is handed to the network. Returns at once and never throws; works on any thread, before <see cref="Attach"/>, after
    /// the library closed, and more than once.
    /// </summary>
    public void Close()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
        {
            return;
        }

        try
        {
            // Not on the caller's thread, which code that waits for this could hold up; and not on the thread pool, which can be busy.
            new Thread(BreakOff) { IsBackground = true, Name = "Close crash reports" }.Start();
        }
        catch (Exception)
        {
            // No thread: what is being sent goes on, everything else is stopped.
        }
    }

    private void BreakOff()
    {
        try
        {
            _stop.Cancel();
        }
        catch (Exception)
        {
            // An error of code that was told to stop; the gate is closed all the same.
        }
    }

    // The library gives its proxy and decompression settings to an HttpClientHandler, its own or the app's; behind the gate it can't see it.
    private static HttpMessageHandler WithSettings(HttpMessageHandler handler, SentryOptions options)
    {
        if (handler is HttpClientHandler client)
        {
            if (options.HttpProxy is { } proxy && client.SupportsProxy)
            {
                client.Proxy = proxy;
                client.UseProxy = true;
            }

            if (client.SupportsAutomaticDecompression)
            {
                client.AutomaticDecompression = options.DecompressionMethods;
            }
        }

        return handler;
    }

    private sealed class Handler(CrashSendGate gate, HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (gate.IsClosed)
            {
                return Dropped(request);
            }

            using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, gate._stop.Token);
            try
            {
                return await base.SendAsync(request, either.Token).ConfigureAwait(false);
            }
            catch (Exception) when (gate.IsClosed)
            {
                return Dropped(request);
            }
        }

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (gate.IsClosed)
            {
                return Dropped(request);
            }

            using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, gate._stop.Token);
            try
            {
                return base.Send(request, either.Token);
            }
            catch (Exception) when (gate.IsClosed)
            {
                return Dropped(request);
            }
        }

        // Answered as if it arrived: after an error the library would keep the report and try again later.
        private static HttpResponseMessage Dropped(HttpRequestMessage request) =>
            new(HttpStatusCode.OK) { RequestMessage = request, Content = new StringContent("{}") };
    }

    private sealed class Transport(CrashSendGate gate, ITransport inner) : ITransport
    {
        public async Task SendEnvelopeAsync(Envelope envelope, CancellationToken cancellationToken = default)
        {
            if (gate.IsClosed)
            {
                return;
            }

            using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, gate._stop.Token);
            try
            {
                await inner.SendEnvelopeAsync(envelope, either.Token).ConfigureAwait(false);
            }
            catch (Exception) when (gate.IsClosed)
            {
            }
        }
    }
}
