using System.ComponentModel;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace AutomationPortal.Actions.Documents;

/// <summary>Who owns the listening port the app is about to talk to.</summary>
public sealed record PortalAiHostPortOwner(int ProcessId, string? UserSid, int SessionId, string? PackageFamilyName, string? ExecutableDirectory);

/// <summary>
/// Decides whether the program behind the host's port is really Portal AI Host on this PC, before the access token or any text is
/// sent to it: same Windows user, same session, and either the host's package family (Store build) or, for the portable host, the
/// portable marker file next to its executable. Anything unclear is refused.
/// </summary>
public static class PortalAiHostIdentity
{
    /// <summary>The file the portable Portal AI Host keeps next to its executable.</summary>
    public const string PortableMarkerFileName = "portal-ai-host.portable";

    public static bool IsTrusted(PortalAiHostPortOwner? owner, string? currentUserSid, int currentSessionId,
        IReadOnlyCollection<string> packageFamilies, Func<string, bool> fileExists)
    {
        if (owner is null || string.IsNullOrEmpty(owner.UserSid) || string.IsNullOrEmpty(currentUserSid)) return false;
        if (!string.Equals(owner.UserSid, currentUserSid, StringComparison.OrdinalIgnoreCase)) return false;
        if (owner.SessionId != currentSessionId) return false;
        if (!string.IsNullOrEmpty(owner.PackageFamilyName))
            return packageFamilies.Any(p => string.Equals(p, owner.PackageFamilyName, StringComparison.OrdinalIgnoreCase));
        return !string.IsNullOrEmpty(owner.ExecutableDirectory) && fileExists(Path.Combine(owner.ExecutableDirectory, PortableMarkerFileName));
    }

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

    /// <summary>The real check for a connection to <paramref name="port"/> on 127.0.0.1.</summary>
    internal static bool VerifyPort(int port)
    {
        try
        {
            var owner = NativePortOwner.Find(port);
            using var me = WindowsIdentity.GetCurrent();
            return IsTrusted(owner, me.User?.Value, NativePortOwner.SessionOf(Environment.ProcessId),
                PortalAiHostConstants.PackageFamilyNames, File.Exists);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            return false;
        }
    }
}

/// <summary>
/// Wraps every request to the host: plain http to 127.0.0.1 only, no redirects, no proxy, and a ceiling on how much it will read.
/// </summary>
internal sealed class PortalAiHostGuardHandler : DelegatingHandler
{
    public const long DefaultMaxResponseBytes = 8 * 1024 * 1024;

    private readonly long _maxBytes;

    public PortalAiHostGuardHandler(HttpMessageHandler inner, long maxResponseBytes = DefaultMaxResponseBytes) : base(inner) => _maxBytes = maxResponseBytes;

    /// <summary>The handler for the app: no proxy, no redirects, 127.0.0.1 only, and the port's owner checked on every new connection.</summary>
    public static HttpMessageHandler CreateDefault(bool checkOwner = true, Func<int, bool>? verifyPort = null)
    {
        var verify = verifyPort ?? PortalAiHostIdentity.VerifyPort;
        var sockets = new SocketsHttpHandler
        {
            UseProxy = false,
            Proxy = null,
            AllowAutoRedirect = false,
            UseCookies = false,
            MaxResponseHeadersLength = 32,
            ConnectCallback = async (context, ct) =>
            {
                var endpoint = context.DnsEndPoint;
                if (!IPAddress.TryParse(endpoint.Host, out var ip) || !ip.Equals(IPAddress.Loopback))
                    throw new HttpRequestException("Portal AI Host is only reached on 127.0.0.1.");
                var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(new IPEndPoint(ip, endpoint.Port), ct).ConfigureAwait(false);
                    if (checkOwner && !verify(endpoint.Port))
                        throw new HttpRequestException("The program on that port isn't Portal AI Host.");
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
        };
        return new PortalAiHostGuardHandler(sockets);
    }

    public static bool IsAllowedUri(Uri? uri) =>
        uri is { IsAbsoluteUri: true } && uri.Scheme == Uri.UriSchemeHttp && uri.Host == "127.0.0.1" && string.IsNullOrEmpty(uri.UserInfo);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (!IsAllowedUri(request.RequestUri)) throw new HttpRequestException("Portal AI Host is only reached over http on 127.0.0.1.");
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

/// <summary>Windows calls that find the program listening on a local TCP port.</summary>
internal static class NativePortOwner
{
    private const int AfInet = 2;
    private const int TcpTableOwnerPidListener = 3;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint TokenQuery = 0x0008;
    private const int AppModelErrorNoPackage = 15700;

    [StructLayout(LayoutKind.Sequential)]
    private struct TcpRowOwnerPid
    {
        public uint State;
        public uint LocalAddr;
        public uint LocalPort;
        public uint RemoteAddr;
        public uint RemotePort;
        public uint OwningPid;
    }

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int family, int tableClass, uint reserved);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ProcessIdToSessionId(int pid, out int session);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageNameW(IntPtr process, int flags, StringBuilder name, ref int size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetPackageFamilyName(IntPtr process, ref int length, StringBuilder? name);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr token, int infoClass, IntPtr info, int length, out int returned);

    public static int SessionOf(int pid) => ProcessIdToSessionId(pid, out var s) ? s : -1;

    public static PortalAiHostPortOwner? Find(int port)
    {
        var pid = ListenerPid(port);
        if (pid is null) return null;
        var process = OpenProcess(ProcessQueryLimitedInformation, false, pid.Value);
        if (process == IntPtr.Zero) return null;
        try
        {
            return new PortalAiHostPortOwner(pid.Value, UserSid(process), SessionOf(pid.Value), PackageFamily(process), ExecutableDirectory(process));
        }
        finally { CloseHandle(process); }
    }

    private static int? ListenerPid(int port)
    {
        var size = 0;
        GetExtendedTcpTable(IntPtr.Zero, ref size, false, AfInet, TcpTableOwnerPidListener, 0);
        for (var attempt = 0; attempt < 4; attempt++)
        {
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                var result = GetExtendedTcpTable(buffer, ref size, false, AfInet, TcpTableOwnerPidListener, 0);
                if (result == 122) continue; // the table grew: ask again with the new size
                if (result != 0) return null;
                var count = Marshal.ReadInt32(buffer);
                var rowSize = Marshal.SizeOf<TcpRowOwnerPid>();
                int? found = null;
                for (var i = 0; i < count; i++)
                {
                    var row = Marshal.PtrToStructure<TcpRowOwnerPid>(buffer + 4 + i * rowSize);
                    // The port is stored in network byte order in the low 16 bits.
                    var localPort = (int)(((row.LocalPort & 0xFF) << 8) | ((row.LocalPort >> 8) & 0xFF));
                    if (localPort != port) continue;
                    var address = new IPAddress(row.LocalAddr);
                    if (!address.Equals(IPAddress.Loopback) && !address.Equals(IPAddress.Any)) continue;
                    // Two different programs on the same port (one on 127.0.0.1, one on all addresses) is not something to trust.
                    if (found is not null && found != (int)row.OwningPid) return null;
                    found = (int)row.OwningPid;
                }
                return found;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        return null;
    }

    private static string? UserSid(IntPtr process)
    {
        if (!OpenProcessToken(process, TokenQuery, out var token)) return null;
        try
        {
            GetTokenInformation(token, 1, IntPtr.Zero, 0, out var needed);
            if (needed <= 0) return null;
            var buffer = Marshal.AllocHGlobal(needed);
            try
            {
                if (!GetTokenInformation(token, 1, buffer, needed, out _)) return null;
                var sidPointer = Marshal.ReadIntPtr(buffer);
                return new SecurityIdentifier(sidPointer).Value;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        finally { CloseHandle(token); }
    }

    private static string? PackageFamily(IntPtr process)
    {
        var length = 0;
        var rc = GetPackageFamilyName(process, ref length, null);
        if (rc == AppModelErrorNoPackage || length <= 0) return null;
        var name = new StringBuilder(length);
        return GetPackageFamilyName(process, ref length, name) == 0 ? name.ToString() : null;
    }

    private static string? ExecutableDirectory(IntPtr process)
    {
        var size = 1024;
        var name = new StringBuilder(size);
        return QueryFullProcessImageNameW(process, 0, name, ref size) ? Path.GetDirectoryName(name.ToString()) : null;
    }
}
