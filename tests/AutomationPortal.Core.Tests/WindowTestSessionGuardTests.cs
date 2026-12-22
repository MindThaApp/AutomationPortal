using System.Text.RegularExpressions;
using AutomationPortal.Flyout.Tests;
using Xunit;

namespace AutomationPortal.Core.Tests;

public sealed class WindowTestSessionGuardTests
{
    private const string ExpectedReason = "opens windows: run in the isolated test session";

    private const string HiddenLaunchReason = "opens windows: a child process cannot be placed on a hidden desktop here";

    [Theory]
    // owner console session, default desktop: always blocked (a leftover flag file cannot matter: there is no flag input)
    [InlineData(1, 1u, "OwnerUser", "Default", true, ExpectedReason)]
    [InlineData(1, 1u, "TEST-PC\\OwnerUser", "Default", true, ExpectedReason)]
    [InlineData(1, 1u, "SpTest", "Default", true, ExpectedReason)]
    [InlineData(1, 1u, "TEST-PC\\SpTest", "default", true, ExpectedReason)]
    [InlineData(2, 1u, "OwnerUser", "Default", true, ExpectedReason)]
    [InlineData(2, 1u, "TEST-PC\\OwnerUser", "Default", true, ExpectedReason)]
    [InlineData(2, 1u, "", "Default", true, ExpectedReason)]
    [InlineData(2, 1u, null, "Default", true, ExpectedReason)]
    [InlineData(2, 1u, "SpTest2", "Default", true, ExpectedReason)]
    // proven test session: SpTest in a non-console session
    [InlineData(2, 1u, "SpTest", "Default", true, null)]
    [InlineData(2, 1u, "sptest", "Default", true, null)]
    [InlineData(2, 1u, "TEST-PC\\SpTest", "Default", true, null)]
    [InlineData(2, 1u, "SpTest", null, true, null)]
    // proven hidden desktop (name known and not Default)
    [InlineData(1, 1u, "OwnerUser", "PortalTestDesktop", false, null)]
    [InlineData(1, 1u, "OwnerUser", "PortalTestDesktop", true, HiddenLaunchReason)]
    // Default desktop + owner account: blocked
    [InlineData(2, 1u, "OwnerUser", "Default", false, ExpectedReason)]
    // fail closed: unknown inputs never open it
    [InlineData(1, 1u, "OwnerUser", null, false, ExpectedReason)]
    [InlineData(1, 1u, "OwnerUser", "", false, ExpectedReason)]
    [InlineData(1, 1u, "OwnerUser", "   ", false, ExpectedReason)]
    [InlineData(-1, 1u, "SpTest", "Default", true, ExpectedReason)]
    [InlineData(2, uint.MaxValue, "SpTest", "Default", true, ExpectedReason)]
    [InlineData(2, 1u, null, null, false, ExpectedReason)]
    [InlineData(2, 1u, "", null, false, ExpectedReason)]
    public void Decision_matches_session_user_and_desktop_rules(
        int currentSessionId,
        uint activeConsoleSessionId,
        string? currentUserName,
        string? desktopName,
        bool launchesChildProcess,
        string? expectedReason)
    {
        var actual = WindowTestSessionGuard.SkipReasonIfBlocked(
            currentSessionId,
            activeConsoleSessionId,
            currentUserName,
            desktopName,
            launchesChildProcess);

        Assert.Equal(expectedReason, actual);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData(" ", false)]
    [InlineData("Default", false)]
    [InlineData("default", false)]
    [InlineData("PortalTestDesktop", true)]
    public void IsHiddenDesktopName_fails_closed_on_unknown_and_Default(string? name, bool expected)
    {
        Assert.Equal(expected, WindowTestSessionGuard.IsHiddenDesktopName(name));
    }

    [Fact]
    public void Retired_owner_away_flag_is_never_read_by_the_guard_or_any_test_source()
    {
        var repoRoot = FindRepoRoot();
        var retired = string.Concat("owner", "-away", ".", "flag");
        var self = Path.GetFullPath(Path.Combine(repoRoot, "tests", "AutomationPortal.Core.Tests", "WindowTestSessionGuardTests.cs"));
        var sep = Path.DirectorySeparatorChar;

        foreach (var file in Directory.EnumerateFiles(Path.Combine(repoRoot, "tests"), "*.cs", SearchOption.AllDirectories)
                     .Where(p => !p.Contains($"{sep}obj{sep}", StringComparison.OrdinalIgnoreCase)
                              && !p.Contains($"{sep}bin{sep}", StringComparison.OrdinalIgnoreCase)
                              && !string.Equals(Path.GetFullPath(p), self, StringComparison.OrdinalIgnoreCase)))
        {
            var text = File.ReadAllText(file);
            Assert.DoesNotContain(retired, text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("OwnerAwayFlag", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Flyout_tests_never_start_processes_through_the_shell()
    {
        var repoRoot = FindRepoRoot();
        var dir = Path.Combine(repoRoot, "tests", "AutomationPortal.Flyout.Tests");
        var sep = Path.DirectorySeparatorChar;
        foreach (var file in Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories)
                     .Where(p => !p.Contains($"{sep}obj{sep}", StringComparison.OrdinalIgnoreCase)
                              && !p.Contains($"{sep}bin{sep}", StringComparison.OrdinalIgnoreCase)))
        {
            var text = File.ReadAllText(file);
            Assert.DoesNotContain("UseShellExecute = true", text, StringComparison.Ordinal);
            Assert.DoesNotContain("UseShellExecute=true", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Flyout_tests_all_pass_through_WindowTestSessionGuard_before_starting_processes_or_windows()
    {
        var repoRoot = FindRepoRoot();
        var flyoutTestsDir = Path.Combine(repoRoot, "tests", "AutomationPortal.Flyout.Tests");
        Assert.True(Directory.Exists(flyoutTestsDir), $"Missing {flyoutTestsDir}");

        var guardPath = Path.Combine(flyoutTestsDir, "WindowTestSessionGuard.cs");
        Assert.True(File.Exists(guardPath), $"Missing {guardPath}");
        var guardSource = File.ReadAllText(guardPath);
        Assert.Contains("WTSGetActiveConsoleSessionId", guardSource, StringComparison.Ordinal);
        Assert.Contains(ExpectedReason, guardSource, StringComparison.Ordinal);
        Assert.Contains("GetThreadDesktop", guardSource, StringComparison.Ordinal);
        Assert.Contains("GetUserObjectInformation", guardSource, StringComparison.Ordinal);
        Assert.DoesNotContain("GetEnvironmentVariable", guardSource, StringComparison.Ordinal);

        var csFiles = Directory.EnumerateFiles(flyoutTestsDir, "*.cs", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                     && !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                     && !string.Equals(Path.GetFullPath(p), Path.GetFullPath(guardPath), StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();

        Assert.NotEmpty(csFiles);

        var testMethodCount = 0;

        foreach (var file in csFiles)
        {
            var text = File.ReadAllText(file);
            var rel = Path.GetRelativePath(repoRoot, file);

            Assert.DoesNotContain("PORTAL_OWNER_AWAY_FLAG", text, StringComparison.Ordinal);
            Assert.DoesNotContain("IsOwnerAwayFlagPresent", text, StringComparison.Ordinal);
            Assert.DoesNotContain("OwnerAwayFlagExists", text, StringComparison.Ordinal);
            Assert.DoesNotContain("AP_REAL_SCREEN_TESTS", text, StringComparison.Ordinal);

            if (text.Contains("class RealScreenFactAttribute", StringComparison.Ordinal))
            {
                var ctorBody = ExtractMethodBody(text, "public RealScreenFactAttribute");
                Assert.Contains("WindowTestSessionGuard.EvaluateCurrentProcess(", ctorBody, StringComparison.Ordinal);
            }

            if (text.Contains("void RunSerialised(", StringComparison.Ordinal))
            {
                var helperBody = ExtractMethodBody(text, "void RunSerialised");
                var guardCall = helperBody.IndexOf("WindowTestSessionGuard.ThrowIfBlocked(", StringComparison.Ordinal);
                Assert.True(guardCall >= 0, $"{rel}: RunSerialised must call WindowTestSessionGuard.ThrowIfBlocked().");
                var mutexCall = helperBody.IndexOf("new Mutex", StringComparison.Ordinal);
                if (mutexCall >= 0)
                {
                    Assert.True(guardCall < mutexCall, $"{rel}: WindowTestSessionGuard.ThrowIfBlocked() must run before Mutex/Thread.");
                }
            }

            if (text.Contains("void RequireRealScreen(", StringComparison.Ordinal))
            {
                var helperBody = ExtractMethodBody(text, "void RequireRealScreen");
                Assert.Contains("WindowTestSessionGuard.ThrowIfBlocked(", helperBody, StringComparison.Ordinal);
            }

            if (Regex.IsMatch(text, @"\[(?:RealScreenFact|Fact|Theory)\b"))
            {
                Assert.DoesNotContain("[Fact]", text, StringComparison.Ordinal);
                Assert.DoesNotContain("[Theory]", text, StringComparison.Ordinal);
                Assert.Contains("RealScreenFact", text, StringComparison.Ordinal);

                foreach (var body in ExtractTestMethodBodies(text))
                {
                    testMethodCount++;
                    Assert.Contains("RunSerialised(", body, StringComparison.Ordinal);
                }
            }
        }

        Assert.True(testMethodCount >= 7, $"Expected at least 7 test methods in AutomationPortal.Flyout.Tests, found {testMethodCount}.");
    }

    [Fact]
    public void Every_window_flyout_test_reports_skipped_outside_test_session_and_never_returns_silently()
    {
        var blockedReasons = new[]
        {
            WindowTestSessionGuard.SkipReasonIfBlocked(1, 1u, "OwnerUser", "Default", launchesChildProcess: true),
            WindowTestSessionGuard.SkipReasonIfBlocked(2, 1u, "OwnerUser", "Default", launchesChildProcess: false),
            WindowTestSessionGuard.SkipReasonIfBlocked(1, 1u, "OwnerUser", "PortalTestDesktop", launchesChildProcess: true),
            WindowTestSessionGuard.SkipReasonIfBlocked(1, 1u, "SpTest", "Default", launchesChildProcess: true),
        };

        foreach (var reason in blockedReasons)
        {
            Assert.False(string.IsNullOrWhiteSpace(reason));
            var ex = Assert.Throws<InvalidOperationException>(() => WindowTestSessionGuard.ThrowIfReason(reason));
            Assert.Equal(reason, ex.Message);
        }

        if (WindowTestSessionGuard.EvaluateCurrentProcess() is { } currentReason)
        {
            var ex = Assert.Throws<InvalidOperationException>(() => WindowTestSessionGuard.ThrowIfBlocked());
            Assert.Equal(currentReason, ex.Message);
        }

        var repoRoot = FindRepoRoot();
        var flyoutTestsDir = Path.Combine(repoRoot, "tests", "AutomationPortal.Flyout.Tests");
        var guardPath = Path.Combine(flyoutTestsDir, "WindowTestSessionGuard.cs");
        var csFiles = Directory.EnumerateFiles(flyoutTestsDir, "*.cs", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                     && !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                     && !string.Equals(Path.GetFullPath(p), Path.GetFullPath(guardPath), StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();

        Assert.NotEmpty(csFiles);
        var foundRealScreenAttribute = false;
        var testMethodCount = 0;

        foreach (var file in csFiles)
        {
            var text = File.ReadAllText(file);
            var rel = Path.GetRelativePath(repoRoot, file);

            Assert.DoesNotMatch(
                @"(?:WindowTestSessionGuard\.\w+|EvaluateCurrentProcess|SkipReasonIfBlocked|ThrowIfBlocked|SkipIfBlocked)\s*\([^)]*\)[^;{}]*\breturn\s*;",
                text);

            if (text.Contains("class RealScreenFactAttribute", StringComparison.Ordinal))
            {
                foundRealScreenAttribute = true;
                var ctorBody = ExtractMethodBody(text, "public RealScreenFactAttribute");
                Assert.Contains("WindowTestSessionGuard.EvaluateCurrentProcess(", ctorBody, StringComparison.Ordinal);
                Assert.Matches(@"\bSkip\s*=", ctorBody);
                Assert.DoesNotMatch(@"\breturn\s*;", ctorBody);
            }

            if (text.Contains("void RunSerialised(", StringComparison.Ordinal))
            {
                var helperBody = ExtractMethodBody(text, "void RunSerialised");
                Assert.Contains("WindowTestSessionGuard.ThrowIfBlocked(", helperBody, StringComparison.Ordinal);
                Assert.DoesNotMatch(@"\breturn\s*;", helperBody);
            }

            if (Regex.IsMatch(text, @"\[(?:RealScreenFact|Fact|Theory)\b"))
            {
                Assert.DoesNotContain("[Fact]", text, StringComparison.Ordinal);
                Assert.DoesNotContain("[Theory]", text, StringComparison.Ordinal);

                foreach (var body in ExtractTestMethodBodies(text))
                {
                    testMethodCount++;
                    Assert.Contains("RunSerialised(", body, StringComparison.Ordinal);
                    Assert.DoesNotMatch(@"^\s*\{\s*(?:if\s*\([^)]*WindowTestSessionGuard[^)]*\)\s*)?return\s*;", body);
                }
            }
        }

        Assert.True(foundRealScreenAttribute, "RealScreenFactAttribute must exist in AutomationPortal.Flyout.Tests.");
        Assert.True(testMethodCount >= 7, $"Expected at least 7 RealScreenFact test methods in AutomationPortal.Flyout.Tests, found {testMethodCount}.");
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "AutomationPortal.sln")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("AutomationPortal.sln not found.");
    }

    private static string ExtractMethodBody(string source, string methodName)
    {
        var match = Regex.Match(source, $@"\b{Regex.Escape(methodName)}\s*\([^)]*\)\s*(?:\{{|=>)");
        Assert.True(match.Success, $"Method {methodName} not found.");
        if (source.Substring(match.Index + match.Length - 2, 2) == "=>")
        {
            var end = source.IndexOf(';', match.Index + match.Length);
            Assert.True(end >= 0, $"Semicolon not found for {methodName}.");
            return source[match.Index..(end + 1)];
        }

        return SliceBalancedBraces(source, match.Index + match.Length - 1);
    }

    private static IEnumerable<string> ExtractTestMethodBodies(string source)
    {
        var matches = Regex.Matches(source, @"\[RealScreenFact[^\]]*\]\s*(?:\[[^\]]*\]\s*)*(?:public|internal|private)\s+(?:async\s+)?(?:Task|void)\s+\w+\s*\([^)]*\)\s*\{");
        foreach (Match match in matches)
        {
            yield return SliceBalancedBraces(source, match.Index + match.Length - 1);
        }
    }

    private static string SliceBalancedBraces(string source, int openBraceIndex)
    {
        var depth = 0;
        for (var i = openBraceIndex; i < source.Length; i++)
        {
            if (source[i] == '{')
            {
                depth++;
            }
            else if (source[i] == '}')
            {
                depth--;
                if (depth == 0)
                {
                    return source[openBraceIndex..(i + 1)];
                }
            }
        }

        throw new InvalidOperationException("Unbalanced braces in source file.");
    }
}
