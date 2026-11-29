// Self-contained (System namespaces only) so other Portal apps can use the same file: change only the namespace.
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace Portal.AiHostGuard;

/// <summary>How far the process behind the host's port can be trusted.</summary>
public enum AiHostTrust
{
    /// <summary>Not checked, or not the Portal AI Host: nothing is sent to it.</summary>
    Refused,

    /// <summary>A portable Portal AI Host (no package to prove who made it), running as this user in this session.</summary>
    Portable,

    /// <summary>The Store Portal AI Host, running as this Windows user in this session.</summary>
    Verified,
}

/// <summary>Facts about one process on a loopback port.</summary>
/// <param name="ProcessId">The owning process.</param>
/// <param name="SameUser">Its token's user is the user this app runs as.</param>
/// <param name="SameSession">It runs in this app's Windows session.</param>
/// <param name="PackageFamilyName">Its package family name, or null when it is not packaged.</param>
/// <param name="ImagePath">The full path of its program, or null when it can't be read.</param>
/// <param name="Sandboxed">Its token is below medium integrity or is an AppContainer token, or could not be read. Such a
/// process may run as this user but cannot be the Host, so it is refused.</param>
public sealed record AiPortOwner(int ProcessId, bool SameUser, bool SameSession, string? PackageFamilyName, string? ImagePath, bool Sandboxed = false);

/// <summary>Finds who owns loopback TCP sockets. The real one asks Windows; tests use a fake.</summary>
public interface IAiPortOwnerProbe
{
    /// <summary>
    /// Every process listening on <paramref name="port"/> where a connection to 127.0.0.1 can reach it: 127.0.0.1, every
    /// IPv4 address, every IPv6 address ([::], dual mode) or ::ffff:127.0.0.1. Empty when nobody listens there.
    /// </summary>
    IReadOnlyList<AiPortOwner> Listeners(int port);

    /// <summary>
    /// The process that owns the server end of the open connection from <paramref name="local"/> (this app's end) to
    /// <paramref name="remote"/>; null when it can't be found.
    /// </summary>
    AiPortOwner? ConnectionPeer(IPEndPoint local, IPEndPoint remote);
}

/// <summary>Decides whether the host's port belongs to the real Portal AI Host before the token or any text is sent.</summary>
public interface IAiHostVerifier
{
    /// <summary>The verdict for whoever listens on 127.0.0.1:<paramref name="port"/>; null when nobody listens there.</summary>
    AiHostTrust? Verify(int port);

    /// <summary>The verdict for the process at the server end of one open connection (checked on every connection).</summary>
    AiHostTrust VerifyConnection(IPEndPoint local, IPEndPoint remote);
}

/// <summary>
/// The check: exactly one process listens on the port, it runs as this Windows user in this session, and it is either the
/// packaged Portal AI Host (package family exactly <see cref="StorePackageFamilyName"/>) or, unpackaged, a
/// "PortalAIHost*.exe" with a <c>portable.marker</c> file next to it (the portable build, shown to the person as unverified).
/// </summary>
public sealed class AiHostVerifier(IAiPortOwnerProbe probe, Func<string, bool>? fileExists = null) : IAiHostVerifier
{
    /// <summary>The Store Portal AI Host's package family name.</summary>
    public const string StorePackageFamilyName = "34458MindtheApp.PortalAIHost_24e29cj9741rt";

    public const string PortableMarker = "portable.marker";

    private readonly Func<string, bool> _fileExists = fileExists ?? File.Exists;

    public static AiHostVerifier ForThisPc() => new(new WindowsPortOwnerProbe());

    public AiHostTrust? Verify(int port)
    {
        if (port is <= 0 or > 65535)
        {
            return AiHostTrust.Refused;
        }

        var owners = probe.Listeners(port);
        if (owners.Count == 0)
        {
            return null;
        }

        // Two different processes on the port (say one on 127.0.0.1 and one on [::]) is a squat: refuse.
        if (owners.Select(o => o.ProcessId).Distinct().Count() != 1)
        {
            return AiHostTrust.Refused;
        }

        // The weakest verdict wins (Refused < Portable < Verified).
        return owners.Select(Judge).Min();
    }

    public AiHostTrust VerifyConnection(IPEndPoint local, IPEndPoint remote) =>
        IPAddress.IsLoopback(remote.Address) && probe.ConnectionPeer(local, remote) is { } owner ? Judge(owner) : AiHostTrust.Refused;

    /// <summary>The verdict for one process.</summary>
    public AiHostTrust Judge(AiPortOwner owner)
    {
        if (!owner.SameUser || !owner.SameSession || owner.Sandboxed || owner.ProcessId <= 0)
        {
            return AiHostTrust.Refused;
        }

        if (owner.PackageFamilyName is { Length: > 0 } family)
        {
            return string.Equals(family, StorePackageFamilyName, StringComparison.Ordinal) ? AiHostTrust.Verified : AiHostTrust.Refused;
        }

        if (owner.ImagePath is not { Length: > 0 } image)
        {
            return AiHostTrust.Refused;
        }

        var name = Path.GetFileName(image);
        var folder = Path.GetDirectoryName(image);
        return name.StartsWith("PortalAIHost", StringComparison.OrdinalIgnoreCase)
            && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrEmpty(folder)
            && _fileExists(Path.Combine(folder, PortableMarker))
            ? AiHostTrust.Portable
            : AiHostTrust.Refused;
    }

    /// <summary>
    /// A <see cref="SocketsHttpHandler.ConnectCallback"/> body: connects to 127.0.0.1 only, then checks the process at the server
    /// end of that very connection, so a host that stopped and was replaced after the port check gets nothing. Throws
    /// <see cref="HttpRequestException"/> (the socket closed) when the owner is not trusted or is not <paramref name="expected"/>.
    /// </summary>
    public static async ValueTask<Stream> ConnectVerifiedAsync(DnsEndPoint endPoint, IAiHostVerifier verifier, AiHostTrust? expected, CancellationToken cancellationToken)
    {
        if (!IPAddress.TryParse(endPoint.Host, out var address) || !address.Equals(IPAddress.Loopback))
        {
            throw new HttpRequestException("Portal AI Host is reached at 127.0.0.1 only.");
        }

        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(new IPEndPoint(address, endPoint.Port), cancellationToken).ConfigureAwait(false);
            var verdict = socket.LocalEndPoint is IPEndPoint local && socket.RemoteEndPoint is IPEndPoint remote
                ? verifier.VerifyConnection(local, remote)
                : AiHostTrust.Refused;
            if (verdict == AiHostTrust.Refused || (expected is { } wanted && verdict != wanted))
            {
                throw new HttpRequestException("The program at Portal AI Host's address is not the one that was checked.");
            }

            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}

/// <summary>Reads the TCP tables (IPv4 and IPv6) and the owning process's user, session, package and program from Windows.</summary>
public sealed partial class WindowsPortOwnerProbe : IAiPortOwnerProbe
{
    private const int AfInet = 2;
    private const int AfInet6 = 23;
    private const int TcpTableOwnerPidListener = 3;
    private const int TcpTableOwnerPidConnections = 4;
    private const uint ErrorInsufficientBuffer = 122;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint TokenQuery = 0x0008;

    /// <summary>One row of a TCP table: addresses (4 or 16 bytes), ports and the owning process.</summary>
    private readonly record struct Row(byte[] LocalAddress, int LocalPort, byte[] RemoteAddress, int RemotePort, int ProcessId);

    public IReadOnlyList<AiPortOwner> Listeners(int port)
    {
        var pids = Rows(AfInet, TcpTableOwnerPidListener)
            .Where(r => r.LocalPort == port && (IsV4Loopback(r.LocalAddress) || IsZero(r.LocalAddress)))
            .Concat(Rows(AfInet6, TcpTableOwnerPidListener)
                .Where(r => r.LocalPort == port && (IsZero(r.LocalAddress) || IsMappedV4Loopback(r.LocalAddress))))
            .Select(r => r.ProcessId)
            .Distinct();
        return [.. pids.Select(Describe)];
    }

    public AiPortOwner? ConnectionPeer(IPEndPoint local, IPEndPoint remote)
    {
        // The server end is the row whose local end is the host's address and whose remote end is this app's socket. A dual
        // mode server keeps the accepted connection in the IPv6 table as ::ffff:127.0.0.1.
        bool Loop(byte[] a) => IsV4Loopback(a) || IsMappedV4Loopback(a);
        var rows = Rows(AfInet, TcpTableOwnerPidConnections).Concat(Rows(AfInet6, TcpTableOwnerPidConnections))
            .Where(r => r.LocalPort == remote.Port && r.RemotePort == local.Port && Loop(r.LocalAddress) && Loop(r.RemoteAddress)
                && r.ProcessId != 0)
            .Select(r => r.ProcessId)
            .Distinct()
            .ToList();
        return rows.Count == 1 ? Describe(rows[0]) : null;
    }

    private static bool IsV4Loopback(byte[] a) => a is [127, 0, 0, 1];

    private static bool IsZero(byte[] a) => a.All(b => b == 0);

    private static bool IsMappedV4Loopback(byte[] a) =>
        a.Length == 16 && a.AsSpan(0, 10).IndexOfAnyExcept((byte)0) < 0 && a[10] == 0xFF && a[11] == 0xFF && a.AsSpan(12).SequenceEqual(new byte[] { 127, 0, 0, 1 });

    private static int Port(uint raw) => (int)(((raw & 0xFF) << 8) | ((raw >> 8) & 0xFF));

    private static List<Row> Rows(int family, int tableClass)
    {
        var rows = new List<Row>();
        var size = 0;
        var result = GetExtendedTcpTable(IntPtr.Zero, ref size, false, family, tableClass, 0);
        for (var attempt = 0; attempt < 4 && result == ErrorInsufficientBuffer; attempt++)
        {
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                result = GetExtendedTcpTable(buffer, ref size, false, family, tableClass, 0);
                if (result != 0)
                {
                    continue;
                }

                var count = Marshal.ReadInt32(buffer);
                for (var i = 0; i < count; i++)
                {
                    if (family == AfInet)
                    {
                        // MIB_TCPROW_OWNER_PID: state, local address, local port, remote address, remote port, process.
                        var row = buffer + sizeof(uint) + i * 24;
                        rows.Add(new Row(
                            BitConverter.GetBytes(Marshal.ReadInt32(row, 4)),
                            Port((uint)Marshal.ReadInt32(row, 8)),
                            BitConverter.GetBytes(Marshal.ReadInt32(row, 12)),
                            Port((uint)Marshal.ReadInt32(row, 16)),
                            Marshal.ReadInt32(row, 20)));
                    }
                    else
                    {
                        // MIB_TCP6ROW_OWNER_PID: local address[16], scope, local port, remote address[16], scope, remote port,
                        // state, process.
                        var row = buffer + sizeof(uint) + i * 56;
                        var localAddress = new byte[16];
                        var remoteAddress = new byte[16];
                        Marshal.Copy(row, localAddress, 0, 16);
                        Marshal.Copy(row + 24, remoteAddress, 0, 16);
                        rows.Add(new Row(localAddress, Port((uint)Marshal.ReadInt32(row, 20)), remoteAddress, Port((uint)Marshal.ReadInt32(row, 44)), Marshal.ReadInt32(row, 52)));
                    }
                }

                return rows;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        return rows;
    }

    private static AiPortOwner Describe(int pid)
    {
        var sameSession = ProcessIdToSessionId((uint)pid, out var session) && session == CurrentSession();
        var process = OpenProcess(ProcessQueryLimitedInformation, false, (uint)pid);
        if (process == IntPtr.Zero)
        {
            return new AiPortOwner(pid, false, sameSession, null, null, Sandboxed: true);
        }

        try
        {
            return new AiPortOwner(pid, SameUser(process), sameSession, PackageFamily(process), ImagePath(process), IsSandboxed(process));
        }
        finally
        {
            CloseHandle(process);
        }
    }

    private static uint CurrentSession() => ProcessIdToSessionId((uint)Environment.ProcessId, out var session) ? session : uint.MaxValue;

    private static bool SameUser(IntPtr process)
    {
        if (!OpenProcessToken(process, TokenQuery, out var token))
        {
            return false;
        }

        try
        {
            using var theirs = new WindowsIdentity(token);
            using var mine = WindowsIdentity.GetCurrent();
            return theirs.User is { } them && mine.User is { } me && them.Equals(me);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
        {
            return false;
        }
        finally
        {
            CloseHandle(token);
        }
    }

    private static unsafe string? PackageFamily(IntPtr process)
    {
        var length = 0u;
        if (GetPackageFamilyName(process, ref length, null) != ErrorInsufficientBuffer || length == 0 || length > 1024)
        {
            return null; // APPMODEL_ERROR_NO_PACKAGE: not packaged.
        }

        var chars = new char[length];
        fixed (char* p = chars)
        {
            return GetPackageFamilyName(process, ref length, p) == 0 ? new string(p, 0, (int)Math.Max(0, length - 1)) : null;
        }
    }

    /// <summary>
    /// True when the process token is below medium integrity, is an AppContainer token, or can't be read (fail closed).
    /// A low-integrity or sandboxed process of this user must never pass as the Host.
    /// </summary>
    internal static unsafe bool IsSandboxed(IntPtr process)
    {
        if (!OpenProcessToken(process, TokenQuery, out var token))
        {
            return true;
        }

        try
        {
            uint isAppContainer = 0;
            if (!GetTokenInformation(token, TokenIsAppContainer, &isAppContainer, sizeof(uint), out _) || isAppContainer != 0)
            {
                return true;
            }

            _ = GetTokenInformation(token, TokenIntegrityLevel, null, 0, out var length);
            if (length == 0 || length > 4096)
            {
                return true;
            }

            var buffer = stackalloc byte[(int)length];
            if (!GetTokenInformation(token, TokenIntegrityLevel, buffer, length, out _))
            {
                return true;
            }

            // TOKEN_MANDATORY_LABEL starts with a pointer to the label SID (S-1-16-<level>).
            var sid = new SecurityIdentifier(*(IntPtr*)buffer);
            var parts = sid.Value.Split('-');
            return !uint.TryParse(parts[^1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var level)
                || level < MediumIntegrity;
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException)
        {
            return true;
        }
        finally
        {
            CloseHandle(token);
        }
    }

    private const int TokenIntegrityLevel = 25;
    private const int TokenIsAppContainer = 29;
    private const uint MediumIntegrity = 0x2000;

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool GetTokenInformation(IntPtr token, int infoClass, void* info, uint length, out uint returned);

    private static unsafe string? ImagePath(IntPtr process)
    {
        var chars = new char[32768];
        var length = (uint)chars.Length;
        fixed (char* p = chars)
        {
            return QueryFullProcessImageName(process, 0, p, ref length) ? new string(p, 0, (int)length) : null;
        }
    }

    [LibraryImport("iphlpapi.dll")]
    private static partial uint GetExtendedTcpTable(IntPtr table, ref int size, [MarshalAs(UnmanagedType.Bool)] bool order, int addressFamily, int tableClass, uint reserved);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ProcessIdToSessionId(uint processId, out uint sessionId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint processId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(IntPtr handle);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [LibraryImport("kernel32.dll")]
    private static unsafe partial uint GetPackageFamilyName(IntPtr process, ref uint length, char* name);

    [LibraryImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool QueryFullProcessImageName(IntPtr process, uint flags, char* name, ref uint length);
}
