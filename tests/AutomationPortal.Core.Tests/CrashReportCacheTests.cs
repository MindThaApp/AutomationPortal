using AutomationPortal.Core;
using CrashPrivacy;
using Xunit;

namespace AutomationPortal.Core.Tests;

public sealed class CrashReportCacheTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ap-crash-cache-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private string CacheFile(string folder)
    {
        var dir = Path.Combine(_root, "CrashReports", folder);
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "report.envelope");
        File.WriteAllText(file, "x");
        return file;
    }

    [Fact]
    public void Folder_carries_current_redactor_version()
    {
        Assert.Equal(Path.Combine(_root, "CrashReports", $"Outbox-{CrashReportRedactor.Version}"), CrashReportCache.Folder(_root));
    }

    [Fact]
    public void Reports_of_an_older_build_are_removed_and_nothing_else_is()
    {
        var old = CacheFile("Outbox");
        var others = new[] { CacheFile("pending"), CacheFile("Outbox-copy"), CacheFile("Outbox (2)"), CacheFile("OutboxOld") };
        var currentDir = CrashReportCache.Folder(_root);
        Directory.CreateDirectory(currentDir);
        var current = Path.Combine(currentDir, "report.envelope");
        File.WriteAllText(current, "x");
        Assert.NotEqual(Path.GetDirectoryName(old), currentDir);

        CrashReportCache.RemoveOlder(_root);

        Assert.False(File.Exists(old));
        Assert.False(Directory.Exists(Path.GetDirectoryName(old)));
        Assert.True(File.Exists(current));
        Assert.All(others, f => Assert.True(File.Exists(f)));

        CrashReportCache.RemoveAll(_root);

        Assert.False(File.Exists(current));
        Assert.All(others, f => Assert.True(File.Exists(f)));
    }

    [Fact]
    public void A_linked_cache_folder_is_not_followed()
    {
        var target = Path.Combine(_root, "elsewhere");
        Directory.CreateDirectory(target);
        var file = Path.Combine(target, "mine.txt");
        File.WriteAllText(file, "x");
        Directory.CreateDirectory(Path.Combine(_root, "CrashReports"));
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(_root, "CrashReports", "Outbox"), target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return; // current account cannot create symlinks
        }

        CrashReportCache.RemoveAll(_root);

        Assert.True(File.Exists(file));
    }

    [Fact]
    public void SetOptedOut_returns_whether_marker_was_written()
    {
        Assert.False(CrashReportCache.SetOptedOut("", true));
        Assert.True(CrashReportCache.SetOptedOut(_root, true));
        Assert.True(CrashReportCache.IsOptedOut(_root));
        Assert.True(CrashReportCache.SetOptedOut(_root, true));

        Assert.False(CrashReportCache.SetOptedOut(_root, false));
        Assert.False(CrashReportCache.IsOptedOut(_root));

        var blockedRoot = Path.Combine(_root, "blocked");
        Directory.CreateDirectory(blockedRoot);
        File.WriteAllText(Path.Combine(blockedRoot, "CrashReports"), "not a directory");
        Assert.False(CrashReportCache.SetOptedOut(blockedRoot, true));
        Assert.False(CrashReportCache.IsOptedOut(blockedRoot));
    }
}
