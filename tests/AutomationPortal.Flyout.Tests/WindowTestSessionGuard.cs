using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AutomationPortal.Flyout.Tests;

internal static class WindowTestSessionGuard
{
    public const string SkipReason = "opens windows: run in the isolated test session";
    public const string TestAccountName = "SpTest";
    public const string DefaultDesktopName = "Default";
    public const string HiddenDesktopLaunchReason = "opens windows: a child process cannot be placed on a hidden desktop here";
    private const uint UoiName = 2;

    /// <summary>
    /// Fails closed. Allowed only when the isolated test session is proven (not the active console
    /// session AND the SpTest account) or, for in-process windows only, a hidden desktop is proven
    /// (desktop name known and not "Default"). A child process started with Process.Start lands on the
    /// process desktop, so on a hidden desktop outside the test session it is refused.
    /// </summary>
    public static string? SkipReasonIfBlocked(
        int currentSessionId,
        uint activeConsoleSessionId,
        string? currentUserName,
        string? desktopName,
        bool launchesChildProcess = true)
    {
        var sessionKnown = currentSessionId >= 0 && activeConsoleSessionId != uint.MaxValue;
        var inConsoleSession = sessionKnown && (uint)currentSessionId == activeConsoleSessionId;
        var isTestAccount = string.Equals(
            StripDomain(currentUserName),
            TestAccountName,
            StringComparison.OrdinalIgnoreCase);

        if (sessionKnown && !inConsoleSession && isTestAccount)
        {
            return null;
        }

        if (IsHiddenDesktopName(desktopName))
        {
            return launchesChildProcess ? HiddenDesktopLaunchReason : null;
        }

        return SkipReason;
    }

    public static bool IsHiddenDesktopName(string? desktopName) =>
        !string.IsNullOrWhiteSpace(desktopName) &&
        !string.Equals(desktopName.Trim(), DefaultDesktopName, StringComparison.OrdinalIgnoreCase);

    public static string? EvaluateCurrentProcess(bool launchesChildProcess = true)
    {
        try
        {
            var currentSessionId = Process.GetCurrentProcess().SessionId;
            var activeConsoleSessionId = OperatingSystem.IsWindows() ? WTSGetActiveConsoleSessionId() : uint.MaxValue;
            return SkipReasonIfBlocked(
                currentSessionId, activeConsoleSessionId, GetCurrentUserName(), GetCurrentDesktopName(), launchesChildProcess);
        }
        catch (Exception)
        {
            return SkipReason;
        }
    }

    public static void ThrowIfBlocked(bool launchesChildProcess = true) =>
        ThrowIfReason(EvaluateCurrentProcess(launchesChildProcess));

    internal static void ThrowIfReason(string? reason)
    {
        if (reason is not null)
        {
            throw new InvalidOperationException(reason);
        }
    }

    private static string? GetCurrentDesktopName()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        var desktop = GetThreadDesktop(GetCurrentThreadId());
        if (desktop == IntPtr.Zero)
        {
            return null;
        }

        var buffer = new char[256];
        var bytes = (uint)(buffer.Length * sizeof(char));
        return GetUserObjectInformationW(desktop, (int)UoiName, buffer, bytes, out var needed) && needed > 2
            ? new string(buffer, 0, (int)(needed / sizeof(char)) - 1)
            : null;
    }

    internal static string StripDomain(string? account)
    {
        if (string.IsNullOrWhiteSpace(account))
        {
            return string.Empty;
        }

        var idx = account.LastIndexOf('\\');
        return idx >= 0 ? account[(idx + 1)..].Trim() : account.Trim();
    }

    private static string GetCurrentUserName()
    {
        if (!OperatingSystem.IsWindows())
        {
            return Environment.UserName;
        }

        var buffer = new char[256];
        var length = (uint)buffer.Length;
        if (GetUserNameW(buffer, ref length) && length > 1)
        {
            return new string(buffer, 0, (int)length - 1);
        }

        return string.Empty;
    }

    [DllImport("kernel32.dll")]
    private static extern uint WTSGetActiveConsoleSessionId();

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetThreadDesktop(uint dwThreadId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetUserObjectInformationW(IntPtr hObj, int nIndex, [Out] char[] pvInfo, uint nLength, out uint lpnLengthNeeded);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetUserNameW([Out] char[] lpBuffer, ref uint pcbBuffer);
}
