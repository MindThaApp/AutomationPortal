using Portal.AiHostGuard;

namespace AutomationPortal.Actions.Documents;

/// <summary>
/// The text in which the host's token is saved: the kind of host that gave it (Store or portable), then the token. One without
/// a kind was saved by an earlier version and counts as one of the Store host.
/// </summary>
internal static class PortalAiHostToken
{
    private const string Store = "store-host:";
    private const string Portable = "portable-host:";

    public static string Mark(AiHostTrust kind, string token) => kind switch
    {
        AiHostTrust.Verified => Store + token,
        AiHostTrust.Portable => Portable + token,
        _ => throw new InvalidOperationException("A token of an unchecked host is not saved."),
    };

    public static (AiHostTrust Kind, string Token)? Read(string? saved)
    {
        if (string.IsNullOrWhiteSpace(saved)) return null;
        var text = saved.Trim();
        var (kind, token) = text.StartsWith(Portable, StringComparison.Ordinal) ? (AiHostTrust.Portable, text[Portable.Length..])
            : (AiHostTrust.Verified, text.StartsWith(Store, StringComparison.Ordinal) ? text[Store.Length..] : text);
        token = token.Trim();
        return token.Length == 0 ? null : (kind, token);
    }
}

/// <summary>Portal AI Host is there, but not the kind (Store or portable) that gave the saved access. Nothing was sent.</summary>
internal sealed class OtherPortalAiHostException() : HttpRequestException("This Portal AI Host hasn't given access yet, so nothing was sent.")
{
    /// <summary>Whether this is behind <paramref name="ex"/>, however deep a library has wrapped it.</summary>
    public static bool IsBehind(Exception? ex) => ex switch
    {
        null => false,
        OtherPortalAiHostException => true,
        AggregateException all => all.InnerExceptions.Any(IsBehind),
        _ => IsBehind(ex.InnerException),
    };
}

/// <summary>One set of connections for each kind of host, so an open connection to one never carries the token of the other.</summary>
internal sealed class ConnectionsByHostKind(IAiHostVerifier verifier) : HttpMessageHandler
{
    /// <summary>The kind of host a request is for; <see cref="PortalAiHostGuardHandler"/> sets it.</summary>
    public static readonly HttpRequestOptionsKey<AiHostTrust> Kind = new("PortalAiHostKind");

    /// <summary>Set on a request that only the kind of host that answered before may get.</summary>
    public static readonly HttpRequestOptionsKey<AiHostTrust> OnlyKind = new("PortalAiHostOnlyKind");

    private readonly HttpMessageInvoker _store = new(Connections(verifier, AiHostTrust.Verified));
    private readonly HttpMessageInvoker _portable = new(Connections(verifier, AiHostTrust.Portable));

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        !request.Options.TryGetValue(Kind, out var kind) ? throw new HttpRequestException("The program on that port wasn't checked, so nothing was sent.")
        : (kind == AiHostTrust.Portable ? _portable : _store).SendAsync(request, cancellationToken);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _store.Dispose();
            _portable.Dispose();
        }
        base.Dispose(disposing);
    }

    internal static SocketsHttpHandler Connections(IAiHostVerifier verifier, AiHostTrust kind) => new()
    {
        UseProxy = false,
        Proxy = null,
        AllowAutoRedirect = false,
        UseCookies = false,
        MaxResponseHeadersLength = 32,
        // The owner of the server end of exactly this connection is verified before a byte is sent.
        ConnectCallback = (context, ct) => AiHostVerifier.ConnectVerifiedAsync(context.DnsEndPoint, verifier, kind, ct),
    };
}
