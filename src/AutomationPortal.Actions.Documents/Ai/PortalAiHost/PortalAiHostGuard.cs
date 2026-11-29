// Helpers every Portal app's Portal AI Host client shares (next to AiHostVerifier.cs). The same file is kept, byte for byte, in
// each app's repository; change it in one place and copy it to the others. It depends on nothing but the .NET base library.
using System.Net.Http;
using System.Text;

namespace Portal.AiHostGuard;

/// <summary>Small helpers every Host client uses: the handler, the address rule, the reply caps and the capped line reader.</summary>
public static class AiHostGuard
{
    /// <summary>Most bytes read from a ping, status, pairing or error reply.</summary>
    public const int MaxSmallReply = 64 * 1024;

    /// <summary>Most characters in one line of a streamed reply; a longer line stops the read.</summary>
    public const int MaxStreamLine = 1024 * 1024;

    public const string OverrideVariable = "PORTAL_AI_HOST_URL";

    /// <summary>The host address from <c>PORTAL_AI_HOST_URL</c>. Debug builds only: a release build never reads it.</summary>
    public static string? OverrideFromEnvironment() =>
#if DEBUG
        Environment.GetEnvironmentVariable(OverrideVariable);
#else
        null;
#endif

    /// <summary>The real handler: never follows a redirect (it could carry the token or the data off this PC), never goes
    /// through a proxy (the host is on this PC only), and checks the process at the server end of every new connection before
    /// anything is sent on it (<see cref="AiHostVerifier.ConnectVerifiedAsync"/>).</summary>
    /// <param name="verifier">Null: the real check.</param>
    /// <param name="expected">What every connection's owner must be judged (null: any trusted owner).</param>
    public static SocketsHttpHandler CreateHandler(IAiHostVerifier? verifier = null, Func<AiHostTrust?>? expected = null)
    {
        verifier ??= AiHostVerifier.ForThisPc();
        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            UseCookies = false,
            Credentials = null,
            ConnectCallback = (context, cancellationToken) => AiHostVerifier.ConnectVerifiedAsync(context.DnsEndPoint, verifier, expected?.Invoke(), cancellationToken),
        };
    }

    /// <summary>Any 3xx answer counts as a failure.</summary>
    public static bool IsRedirect(HttpResponseMessage response) => (int)response.StatusCode is >= 300 and < 400;

    /// <summary>True for <c>http://127.0.0.1:port</c> with an explicit port. "localhost" and IPv6 are refused: the name can be
    /// pointed elsewhere, and the host listens on IPv4.</summary>
    public static bool IsLoopbackHttp(string? url, out string normalised)
    {
        normalised = string.Empty;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttp)
        {
            return false;
        }

        if (uri.Host != "127.0.0.1" || uri.IsDefaultPort || !string.IsNullOrEmpty(uri.UserInfo))
        {
            return false;
        }

        normalised = $"{uri.Scheme}://{uri.Authority}";
        return true;
    }

    /// <summary>Asks <paramref name="verifier"/> about whoever holds the port of <paramref name="baseUrl"/>. Null: nobody
    /// listens. Refused: not the Portal AI Host (also for an address that isn't 127.0.0.1).</summary>
    public static AiHostTrust? Verify(IAiHostVerifier verifier, string baseUrl) =>
        IsLoopbackHttp(baseUrl, out var normalised) ? verifier.Verify(new Uri(normalised).Port) : AiHostTrust.Refused;

    /// <summary>The reply as text when it is at most <see cref="MaxSmallReply"/> bytes; null when it is longer.</summary>
    public static async Task<string?> ReadSmallAsync(HttpContent content, CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength is > MaxSmallReply)
        {
            return null;
        }

        using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var buffer = new byte[MaxSmallReply + 1];
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
        }

        return total > MaxSmallReply ? null : Encoding.UTF8.GetString(buffer, 0, total);
    }
}

/// <summary>Reads UTF-8 lines ("\n", "\r\n" or "\r") and throws <see cref="InvalidDataException"/> on a line longer than the cap.</summary>
public sealed class AiCappedLineReader(Stream stream, int maxLine = AiHostGuard.MaxStreamLine)
{
    private readonly StreamReader _reader = new(stream, Encoding.UTF8, false, 4096, leaveOpen: true);
    private readonly char[] _buffer = new char[4096];
    private readonly StringBuilder _line = new();
    private int _pos;
    private int _len;
    private bool _skipLf;

    public async Task<string?> ReadLineAsync(CancellationToken cancellationToken)
    {
        _line.Clear();
        while (true)
        {
            if (_pos == _len)
            {
                _len = await _reader.ReadAsync(_buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
                _pos = 0;
                if (_len == 0)
                {
                    return _line.Length > 0 ? _line.ToString() : null;
                }
            }

            while (_pos < _len)
            {
                var c = _buffer[_pos++];
                if (_skipLf)
                {
                    _skipLf = false;
                    if (c == '\n')
                    {
                        continue;
                    }
                }

                if (c is '\n' or '\r')
                {
                    _skipLf = c == '\r';
                    return _line.ToString();
                }

                if (_line.Length >= maxLine)
                {
                    throw new InvalidDataException("A line of the reply is too long.");
                }

                _line.Append(c);
            }
        }
    }
}
