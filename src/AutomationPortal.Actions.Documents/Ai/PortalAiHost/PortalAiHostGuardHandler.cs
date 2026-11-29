using System.Net;
using System.Net.Sockets;

namespace AutomationPortal.Actions.Documents;

/// <summary>
/// The development address override and the debug stand-in switch. The check of who owns the host's port is the shared
/// <see cref="Portal.AiHostGuard.AiHostVerifier"/>.
/// </summary>
public static class PortalAiHostIdentity
{
    /// <summary>The development address override. It only exists in debug builds; a release build never reads the variable.</summary>
    public static string? EnvironmentOverride(Func<string, string?> env)
    {
#if DEBUG
        return env(PortalAiHostConstants.UrlEnvironmentVariable);
#else
        _ = env;
        return null;
#endif
    }

    /// <summary>True only in a debug build with the override variable set: a stand-in host then has no package or marker to check.</summary>
    public static bool DebugOverrideActive =>
#if DEBUG
        !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(PortalAiHostConstants.UrlEnvironmentVariable));
#else
        false;
#endif
}

/// <summary>
/// Wraps every request to the host: plain http to 127.0.0.1 only, no redirects, no proxy, and a ceiling on how much it will read.
/// </summary>
internal sealed class PortalAiHostGuardHandler : DelegatingHandler
{
    public const long DefaultMaxResponseBytes = 8 * 1024 * 1024;

    private readonly long _maxBytes;
    private readonly Portal.AiHostGuard.IAiHostVerifier? _verifier;

    /// <param name="verifier">When set, the owner of the host's port is checked before every request, so the token and the
    /// text only go to the real Portal AI Host. Null: no check (a stand-in host in a debug build, or a test).</param>
    public PortalAiHostGuardHandler(HttpMessageHandler inner, long maxResponseBytes = DefaultMaxResponseBytes, Portal.AiHostGuard.IAiHostVerifier? verifier = null) : base(inner)
    {
        _maxBytes = maxResponseBytes;
        _verifier = verifier;
    }

    /// <summary>The handler for the app: no proxy, no redirects, 127.0.0.1 only, and the port's owner checked on every new connection.</summary>
    public static HttpMessageHandler CreateDefault(bool checkOwner = true, Portal.AiHostGuard.IAiHostVerifier? verifier = null)
    {
        verifier ??= Portal.AiHostGuard.AiHostVerifier.ForThisPc();
        var sockets = new SocketsHttpHandler
        {
            UseProxy = false,
            Proxy = null,
            AllowAutoRedirect = false,
            UseCookies = false,
            MaxResponseHeadersLength = 32,
            // With the check on, the owner of the server end of exactly this connection is verified before a byte is sent.
            ConnectCallback = (context, ct) => checkOwner
                ? Portal.AiHostGuard.AiHostVerifier.ConnectVerifiedAsync(context.DnsEndPoint, verifier, null, ct)
                : ConnectPlainAsync(context.DnsEndPoint, ct),
        };
        return new PortalAiHostGuardHandler(sockets, DefaultMaxResponseBytes, checkOwner ? verifier : null);
    }

    private static async ValueTask<Stream> ConnectPlainAsync(DnsEndPoint endpoint, CancellationToken ct)
    {
        if (!IPAddress.TryParse(endpoint.Host, out var ip) || !ip.Equals(IPAddress.Loopback))
            throw new HttpRequestException("Portal AI Host is only reached on 127.0.0.1.");
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(new IPEndPoint(ip, endpoint.Port), ct).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public static bool IsAllowedUri(Uri? uri) =>
        uri is { IsAbsoluteUri: true } && uri.Scheme == Uri.UriSchemeHttp && uri.Host == "127.0.0.1" && !uri.IsDefaultPort && string.IsNullOrEmpty(uri.UserInfo);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (!IsAllowedUri(request.RequestUri)) throw new HttpRequestException("Portal AI Host is only reached over http on 127.0.0.1.");
        if (_verifier is not null && Portal.AiHostGuard.AiHostGuard.Verify(_verifier, request.RequestUri!.GetLeftPart(UriPartial.Authority))
                is not (Portal.AiHostGuard.AiHostTrust.Verified or Portal.AiHostGuard.AiHostTrust.Portable))
            throw new HttpRequestException("The program on that port isn't Portal AI Host, so nothing was sent.");
        var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if ((int)response.StatusCode is >= 300 and < 400)
        {
            response.Dispose();
            throw new HttpRequestException("Portal AI Host answered with a redirect, which is never followed.");
        }
        if (response.Content.Headers.ContentLength is { } length && length > _maxBytes)
        {
            response.Dispose();
            throw new HttpRequestException("Portal AI Host's answer is larger than allowed.");
        }
        var capped = new CappedContent(response.Content, _maxBytes);
        response.Content = capped;
        return response;
    }

    private sealed class CappedContent : HttpContent
    {
        private readonly HttpContent _inner;
        private readonly long _max;

        public CappedContent(HttpContent inner, long max)
        {
            _inner = inner;
            _max = max;
            foreach (var h in inner.Headers) Headers.TryAddWithoutValidation(h.Key, h.Value);
        }

        protected override async Task<Stream> CreateContentReadStreamAsync() => new CappedStream(await _inner.ReadAsStreamAsync().ConfigureAwait(false), _max);

        protected override async Task<Stream> CreateContentReadStreamAsync(CancellationToken cancellationToken) =>
            new CappedStream(await _inner.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false), _max);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            await using var source = await CreateContentReadStreamAsync().ConfigureAwait(false);
            await source.CopyToAsync(stream).ConfigureAwait(false);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _inner.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>Reads at most <c>max</c> bytes, then fails with an <see cref="HttpRequestException"/>.</summary>
    internal sealed class CappedStream(Stream inner, long max) : Stream
    {
        private long _read;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            Count(await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false));

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        private int Count(int n)
        {
            _read += n;
            if (_read > max) throw new HttpRequestException("Portal AI Host's answer is larger than allowed.");
            return n;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
