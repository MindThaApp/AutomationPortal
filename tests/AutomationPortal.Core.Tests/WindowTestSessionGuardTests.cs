using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using AutomationPortal.Flyout.Tests;
using Xunit;

namespace AutomationPortal.Core.Tests;

public class WindowTestSessionGuardTests
{
    private const string ExpectedReason = "opens windows: run in the isolated test session";

    [Theory]
    [InlineData(1u, 1, "RaminAzizi", false, false)]
    [InlineData(1u, 1, "SpTest", false, false)]
    [InlineData(1u, 2, "RaminAzizi", false, false)]
    [InlineData(2u, 2, "RAMIN-PC\\SpTest", false, false)]
    [InlineData(1u, 2, "", false, false)]
    [InlineData(1u, 2, null, false, false)]
    [InlineData(1u, 2, "SpTest", false, true)]
    [InlineData(1u, 2, "sptest", false, true)]
    [InlineData(1u, 2, "RAMIN-PC\\SpTest", false, true)]
    [InlineData(uint.MaxValue, 2, "SpTest", false, true)]
    [InlineData(1u, 1, "RaminAzizi", true, true)]
    [InlineData(1u, 2, "RaminAzizi", true, true)]
    [InlineData(1u, 1, "SpTest", true, true)]
    public void Evaluate_enforces_console_session_test_account_and_flag(
        uint consoleSessionId,
        int currentProcessSessionId,
        string? currentUserName,
        bool ownerAwayFlagPresent,
        bool expectedAllowed)
    {
        var decision = WindowTestSessionGuard.Evaluate(
            consoleSessionId,
            currentProcessSessionId,
            currentUserName,
            ownerAwayFlagPresent);

        Assert.Equal(expectedAllowed, decision.Allowed);
        Assert.Equal(expectedAllowed ? null : ExpectedReason, decision.Reason);
    }

    [Fact]
    public void IsOwnerAwayFlagPresent_detects_flag_file_in_docs_hierarchy()
    {
        var root = Path.Combine(Path.GetTempPath(), "ap-guard-flag-" + Guid.NewGuid().ToString("N"));
        var leaf = Path.Combine(root, "tests", "bin", "Debug");
        Directory.CreateDirectory(leaf);
        try
        {
            Assert.False(WindowTestSessionGuard.IsOwnerAwayFlagPresent(leaf));

            var docs = Path.Combine(root, "docs", "status");
            Directory.CreateDirectory(docs);
            File.WriteAllText(Path.Combine(docs, "owner-away.flag"), "away");

            Assert.True(WindowTestSessionGuard.IsOwnerAwayFlagPresent(leaf));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void Flyout_tests_and_guard_enforce_isolated_session_without_env_var_bypass()
    {
        var root = RepoRoot();
        var flyoutDir = Path.Combine(root, "tests", "AutomationPortal.Flyout.Tests");
        var guardText = File.ReadAllText(Path.Combine(flyoutDir, "WindowTestSessionGuard.cs"));

        Assert.Contains("WTSGetActiveConsoleSessionId", guardText, StringComparison.Ordinal);
        Assert.Contains("SessionId", guardText, StringComparison.Ordinal);
        Assert.Contains("owner-away.flag", guardText, StringComparison.Ordinal);
        Assert.Contains(ExpectedReason, guardText, StringComparison.Ordinal);
        Assert.DoesNotContain("GetEnvironmentVariable", guardText, StringComparison.Ordinal);

        var csFiles = Directory.GetFiles(flyoutDir, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                     && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                     && !string.Equals(Path.GetFileName(f), "WindowTestSessionGuard.cs", StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert.NotEmpty(csFiles);

        var totalFacts = 0;
        foreach (var file in csFiles)
        {
            var text = File.ReadAllText(file);
            Assert.DoesNotContain("[Fact", text, StringComparison.Ordinal);
            Assert.DoesNotContain("[Theory", text, StringComparison.Ordinal);
            Assert.DoesNotContain("AP_REAL_SCREEN_TESTS", text, StringComparison.Ordinal);

            var factAttrCount = Regex.Matches(text, @"\[RealScreenFact\]").Count;
            totalFacts += factAttrCount;
            if (factAttrCount > 0)
            {
                Assert.Contains("WindowTestSessionGuard.EnsureAllowed()", text, StringComparison.Ordinal);
                Assert.Equal(factAttrCount, Regex.Matches(text, @"\[RealScreenFact\]\s*public\s+(?:async\s+Task|void)\s+\w+\s*\(\)\s*\{\s*RunSerialised\(").Count);
            }
        }

        Assert.True(totalFacts >= 7, $"Expected at least 7 guarded flyout tests, found {totalFacts}.");
        var auditText = File.ReadAllText(Path.Combine(flyoutDir, "FlyoutAuditTests.cs"));
        Assert.Contains("WindowTestSessionGuard.GetSkipReason()", auditText, StringComparison.Ordinal);
        foreach (var signature in new[] { "void RunSerialised(", "Process LaunchApp(", "Window CreateOutsideActivator(", "void RequireRealScreen(" })
        {
            var at = auditText.IndexOf(signature, StringComparison.Ordinal);
            Assert.True(at > 0, $"Missing helper {signature}");
            Assert.Contains("WindowTestSessionGuard.EnsureAllowed()", auditText.Substring(at, Math.Min(180, auditText.Length - at)), StringComparison.Ordinal);
        }
    }

    private static string RepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "AutomationPortal.sln")))
        {
            dir = Path.GetDirectoryName(dir);
        }

        return dir ?? throw new InvalidOperationException("AutomationPortal.sln not found.");
    }
}
