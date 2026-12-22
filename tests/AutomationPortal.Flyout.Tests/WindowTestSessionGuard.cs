using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace AutomationPortal.Flyout.Tests;

/// <summary>
/// Prevents window-opening tests from running in the owner's active console session or outside the dedicated test account,
/// unless <c>owner-away.flag</c> is present. No environment variable may bypass this guard.
/// </summary>
public static class WindowTestSessionGuard
{
    public const string SkipReason = "opens windows: run in the isolated test session";
    public const string TestAccountName = "SpTest";

    public readonly record struct GuardDecision(bool Allowed, string? Reason);

    public static GuardDecision Evaluate(
        uint consoleSessionId,
        int currentProcessSessionId,
        string? currentUserName,
        bool ownerAwayFlagPresent)
    {
        if (ownerAwayFlagPresent)
        {
            return new GuardDecision(true, null);
        }

        var isConsoleSession = currentProcessSessionId >= 0 && (uint)currentProcessSessionId == consoleSessionId;
        if (isConsoleSession || !IsTestAccount(currentUserName))
        {
            return new GuardDecision(false, SkipReason);
        }

        return new GuardDecision(true, null);
    }

    public static bool IsTestAccount(string? userName) =>
        string.Equals(StripDomain(userName), TestAccountName, StringComparison.OrdinalIgnoreCase);

    internal static string StripDomain(string? userName)
    {
        if (string.IsNullOrWhiteSpace(userName))
        {
            return string.Empty;
        }

        var trimmed = userName.Trim();
        var slash = trimmed.LastIndexOf('\\');
        if (slash >= 0)
        {
            trimmed = trimmed[(slash + 1)..];
        }

        var at = trimmed.IndexOf('@');
        if (at >= 0)
        {
            trimmed = trimmed[..at];
        }

        return trimmed;
    }

    public static bool IsOwnerAwayFlagPresent(string? baseDirectory = null)
    {
        var dir = new DirectoryInfo(baseDirectory ?? AppContext.BaseDirectory);
        while (dir is not null)
        {
            var docs = Path.Combine(dir.FullName, "docs");
            if (Directory.Exists(docs) && Directory.EnumerateFiles(docs, "owner-away.flag", SearchOption.AllDirectories).Any())
            {
                return true;
            }

            dir = dir.Parent;
        }

        return false;
    }

    public static GuardDecision CurrentDecision()
    {
        if (!OperatingSystem.IsWindows())
        {
            return new GuardDecision(false, SkipReason);
        }

        using var proc = Process.GetCurrentProcess();
        return Evaluate(
            WTSGetActiveConsoleSessionId(),
            proc.SessionId,
            Environment.UserName,
            IsOwnerAwayFlagPresent());
    }

    public static string? GetSkipReason() => CurrentDecision().Reason;

    public static void EnsureAllowed()
    {
        var decision = CurrentDecision();
        if (!decision.Allowed)
        {
            throw new InvalidOperationException(decision.Reason!);
        }
    }

    [DllImport("kernel32.dll")]
    private static extern uint WTSGetActiveConsoleSessionId();
}
