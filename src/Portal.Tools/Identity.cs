using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace Portal.Tools;

/// <summary>
/// What a genuine peer looks like: its package family names and, for the portable build, its exe name and the marker
/// file that build keeps next to its exe. The marker differs per app (AI Portal "portable.flag", Host
/// "portable.marker", Studio "StudioPortal.portable"), so there is no default. PortableExeName is an exact name, or
/// "Prefix*.exe" for any exe whose name starts with Prefix.
/// </summary>
public sealed record IdentityPolicy(
    string DisplayName,
    IReadOnlyList<string> PackageFamilyNames,
    string? PortableExeName = null,
    string? PortableMarker = null)
{
    public bool MatchesExe(string fileName)
    {
        if (PortableExeName is null) return false;
        if (PortableExeName.EndsWith("*.exe", StringComparison.Ordinal))
        {
            var prefix = PortableExeName[..^5];
            return prefix.Length > 0 && fileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                && fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
        }
        return string.Equals(fileName, PortableExeName, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Accepts any process of the current user. Only for development overrides.</summary>
    public static IdentityPolicy SameUserOnly(string displayName) => new(displayName, [], null) { AnyProcessOfUser = true };

    public bool AnyProcessOfUser { get; init; }
}

/// <summary>Facts about a peer process, read while its handle was held open.</summary>
/// <param name="Sandboxed">Below medium integrity, an AppContainer token, or unreadable: never trusted.</param>
public sealed record PeerIdentity(int ProcessId, string? UserSid, string? PackageFamilyName, string? ImagePath, bool Sandboxed = false);

public static class PeerRejection
{
    public const string WrongUser = "wrong_user";
    public const string WrongPackage = "wrong_package";
    public const string NotPortable = "not_portable";
    public const string UnknownApp = "unknown_app";
    public const string Gone = "gone";
    public const string Sandboxed = "sandboxed";
    public const string WrongSession = "wrong_session";
}

public sealed class PeerRejectedException(string reason, string appName)
    : IOException($"The program answering is not the real {appName} ({reason}).")
{
    public string Reason { get; } = reason;
}

/// <summary>Decides whether a peer matches a policy. Pure, so every rule is testable without real processes.</summary>
public static class PeerVerifier
{
    /// <summary>Returns null when the peer is accepted, else a <see cref="PeerRejection"/> reason.</summary>
    public static string? Evaluate(PeerIdentity peer, IdentityPolicy policy, string currentUserSid, Func<string, bool> fileExists)
    {
        if (peer.UserSid is null || !string.Equals(peer.UserSid, currentUserSid, StringComparison.OrdinalIgnoreCase))
            return PeerRejection.WrongUser;
        if (peer.Sandboxed) return PeerRejection.Sandboxed;
        if (policy.AnyProcessOfUser) return null;
        if (!string.IsNullOrEmpty(peer.PackageFamilyName))
        {
            return policy.PackageFamilyNames.Contains(peer.PackageFamilyName, StringComparer.OrdinalIgnoreCase)
                ? null
                : PeerRejection.WrongPackage;
        }
        if (policy.PortableExeName is null || policy.PortableMarker is null || string.IsNullOrEmpty(peer.ImagePath)) return PeerRejection.NotPortable;
        if (!policy.MatchesExe(Path.GetFileName(peer.ImagePath))) return PeerRejection.UnknownApp;
        var folder = Path.GetDirectoryName(peer.ImagePath);
        return folder is not null && fileExists(Path.Combine(folder, policy.PortableMarker)) ? null : PeerRejection.NotPortable;
    }
}

/// <summary>Reads a live process's identity and checks it, holding the process handle for the whole check.</summary>
public static partial class ProcessIdentityVerifier
{
    private static readonly Lazy<string> CurrentSid = new(() => WindowsIdentity.GetCurrent().User?.Value ?? "");

    public static string CurrentUserSid => CurrentSid.Value;

    private static readonly Lazy<uint> CurrentSession = new(() => (uint)Environment.ProcessId is var pid && Native.ProcessIdToSessionId(pid, out var s) ? s : uint.MaxValue);

    /// <summary>The Windows session this process runs in. Only callers from the same session are served.</summary>
    public static uint CurrentSessionId => CurrentSession.Value;

    /// <summary>Throws <see cref="PeerRejectedException"/> unless process <paramref name="pid"/> matches the policy.</summary>
    /// <param name="requeryPid">Asks the connection again for its peer after the facts were read; a different answer
    /// (the peer left and another took its place) is refused.</param>
    public static PeerIdentity Verify(int pid, IdentityPolicy policy, Func<int?>? requeryPid = null)
    {
        using var process = Native.OpenProcess(Native.ProcessQueryLimitedInformation, false, (uint)pid);
        if (process.IsInvalid) throw new PeerRejectedException(PeerRejection.Gone, policy.DisplayName);
        var identity = new PeerIdentity(pid, ReadUserSid(process), ReadPackageFamilyName(process), ReadImagePath(process), IsSandboxed(process));
        if (!Native.GetExitCodeProcess(process, out var code) || code != Native.StillActive || (requeryPid is not null && requeryPid() != pid))
            throw new PeerRejectedException(PeerRejection.Gone, policy.DisplayName);
        if (!Native.ProcessIdToSessionId((uint)pid, out var peerSession) || peerSession != CurrentSessionId)
            throw new PeerRejectedException(PeerRejection.WrongSession, policy.DisplayName);
        if (PeerVerifier.Evaluate(identity, policy, CurrentUserSid, File.Exists) is { } reason)
            throw new PeerRejectedException(reason, policy.DisplayName);
        return identity;
    }

    internal static string? ReadUserSid(SafeProcessHandle process)
    {
        if (!Native.OpenProcessToken(process, Native.TokenQuery, out var token)) return null;
        using (token)
        {
            using var id = new WindowsIdentity(token.DangerousGetHandle());
            return id.User?.Value;
        }
    }

    /// <summary>True when the token is below medium integrity, an AppContainer token, or unreadable (fail closed).</summary>
    internal static unsafe bool IsSandboxed(SafeProcessHandle process)
    {
        if (!Native.OpenProcessToken(process, Native.TokenQuery, out var token)) return true;
        using (token)
        {
            uint isAppContainer = 0;
            if (!Native.GetTokenInformation(token, 29, &isAppContainer, sizeof(uint), out _) || isAppContainer != 0) return true;
            _ = Native.GetTokenInformation(token, 25, null, 0, out var length);
            if (length == 0 || length > 4096) return true;
            var buffer = stackalloc byte[(int)length];
            if (!Native.GetTokenInformation(token, 25, buffer, length, out _)) return true;
            try
            {
                // TOKEN_MANDATORY_LABEL starts with a pointer to the label SID, S-1-16-<level>; medium is 0x2000.
                var sid = new SecurityIdentifier(*(IntPtr*)buffer).Value;
                return !uint.TryParse(sid[(sid.LastIndexOf('-') + 1)..], System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out var level) || level < 0x2000;
            }
            catch (ArgumentException)
            {
                return true;
            }
        }
    }

    internal static unsafe string? ReadPackageFamilyName(SafeProcessHandle process)
    {
        uint length = 0;
        var rc = Native.GetPackageFamilyName(process, ref length, null);
        if (rc == Native.AppModelErrorNoPackage) return null;
        if (rc != Native.ErrorInsufficientBuffer || length == 0 || length > 1024) throw new Win32Exception(rc);
        var buffer = new char[length];
        fixed (char* p = buffer)
        {
            rc = Native.GetPackageFamilyName(process, ref length, p);
        }
        if (rc != 0) throw new Win32Exception(rc);
        return new string(buffer, 0, (int)Math.Max(0, length - 1));
    }

    internal static unsafe string? ReadImagePath(SafeProcessHandle process)
    {
        var buffer = new char[32768];
        var size = (uint)buffer.Length;
        fixed (char* p = buffer)
        {
            if (!Native.QueryFullProcessImageName(process, 0, p, ref size)) return null;
        }
        return new string(buffer, 0, (int)size);
    }

    internal static partial class Native
    {
        public const uint ProcessQueryLimitedInformation = 0x1000;
        public const uint TokenQuery = 0x0008;
        public const uint StillActive = 259;
        public const int AppModelErrorNoPackage = 15700;
        public const int ErrorInsufficientBuffer = 122;

        [LibraryImport("kernel32.dll", SetLastError = true)]
        public static partial SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint pid);

        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool GetExitCodeProcess(SafeProcessHandle process, out uint exitCode);

        [LibraryImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);

        [LibraryImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static unsafe partial bool GetTokenInformation(SafeAccessTokenHandle token, int infoClass, void* info, uint length, out uint returned);

        [LibraryImport("kernel32.dll")]
        public static unsafe partial int GetPackageFamilyName(SafeProcessHandle process, ref uint length, char* name);

        [LibraryImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static unsafe partial bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, char* name, ref uint size);

        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool GetNamedPipeServerProcessId(SafeHandle pipe, out uint pid);

        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool GetNamedPipeClientProcessId(SafeHandle pipe, out uint pid);

        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool GetNamedPipeClientSessionId(SafeHandle pipe, out uint sessionId);

        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static partial bool ProcessIdToSessionId(uint pid, out uint sessionId);
    }
}
