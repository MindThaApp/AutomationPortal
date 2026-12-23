using System;
using System.IO;
using System.Runtime.CompilerServices;
using Xunit;

namespace AutomationPortal.TestSupport;

/// <summary>
/// Compiled into every test project (tests/Directory.Build.props). Before anything in the assembly runs, it gives the run a temp data root of
/// its own and turns on the guard (RealDataGuard in Core) that makes any use of the real data folders throw. Programs started by a test
/// inherit both. It only uses variable names, because not every test project references Core.
/// </summary>
internal static class TestDataRoot
{
    /// <summary>This run's own folder.</summary>
    internal static readonly string Folder = Path.Combine(Path.GetTempPath(), "automationportal-tests", "run-" + Guid.NewGuid().ToString("N"));

    /// <summary>Held open for the whole run: a folder whose lock is held belongs to a run that is still going.</summary>
    internal const string LockName = "run.lock";

    private static FileStream? _lock;

    [ModuleInitializer]
    internal static void Use()
    {
        Environment.SetEnvironmentVariable("AUTOMATIONPORTAL_NO_REAL_DATA", "1");
        Environment.SetEnvironmentVariable("AUTOMATIONPORTAL_DATA_ROOT", Folder);
        Environment.SetEnvironmentVariable("AUTOMATIONPORTAL_LOG", Path.Combine(Folder, "app.log"));
        Refusals.Watch();
        Directory.CreateDirectory(Folder);
        _lock = HoldLock(Folder);
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            _lock.Dispose();
            try { if (Directory.Exists(Folder)) Remove(new DirectoryInfo(Folder)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        };
        RemoveOldRunFolders(Path.GetDirectoryName(Folder)!);
    }

    internal static FileStream HoldLock(string folder) => new(Path.Combine(folder, LockName), FileMode.CreateNew, FileAccess.Write, FileShare.None);

    /// <summary>
    /// Removes folders an earlier run couldn't remove (a font still in use, a stopped run): only folders named run-&lt;guid&gt; directly under
    /// <paramref name="parent"/>, only a day after their last change, and never one whose run still holds its lock. Links are left alone,
    /// and a link inside a removed folder goes without what it leads to.
    /// </summary>
    internal static void RemoveOldRunFolders(string parent, TimeSpan? minAge = null)
    {
        try
        {
            var root = new DirectoryInfo(parent);
            if (!root.Exists || (root.Attributes & FileAttributes.ReparsePoint) != 0) return;
            foreach (var old in root.GetDirectories("run-*"))
            {
                if (!Guid.TryParseExact(old.Name[4..], "N", out _) || (old.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                if (DateTime.UtcNow - old.LastWriteTimeUtc < (minAge ?? TimeSpan.FromDays(1))) continue;
                try
                {
                    if (IsLocked(Path.Combine(old.FullName, LockName))) continue;
                    Remove(old);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Deletes a run folder. A read-only item would stop the delete, so that attribute goes first.</summary>
    private static void Remove(DirectoryInfo folder)
    {
        ClearReadOnly(folder);
        folder.Delete(recursive: true);
    }

    /// <summary>The item and what is in it. A link is skipped: neither it nor what it leads to is changed.</summary>
    private static void ClearReadOnly(FileSystemInfo item)
    {
        if ((item.Attributes & FileAttributes.ReparsePoint) != 0) return;
        if ((item.Attributes & FileAttributes.ReadOnly) != 0) item.Attributes &= ~FileAttributes.ReadOnly;
        if (item is not DirectoryInfo folder) return;
        foreach (var child in folder.GetFileSystemInfos()) ClearReadOnly(child);
    }

    /// <summary>True when another run holds the lock, or that can't be told. A folder without a lock file is from before there was one.</summary>
    private static bool IsLocked(string file)
    {
        if (!File.Exists(file)) return false;
        try { using var _ = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None); return false; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
    }
}

public class TestDataRootTests
{
    [Fact]
    public void A_refusal_that_no_test_expected_fails_this_run() => Assert.True(GuardedTestFramework.IsRunning);

    [Fact]
    public void This_test_project_runs_with_a_temp_data_root_and_the_guard_on()
    {
        Assert.Equal("1", Environment.GetEnvironmentVariable("AUTOMATIONPORTAL_NO_REAL_DATA"));
        Assert.Equal(TestDataRoot.Folder, Environment.GetEnvironmentVariable("AUTOMATIONPORTAL_DATA_ROOT"));
        Assert.StartsWith(Path.GetTempPath(), TestDataRoot.Folder);
        Assert.Equal(Path.Combine(TestDataRoot.Folder, "app.log"), Environment.GetEnvironmentVariable("AUTOMATIONPORTAL_LOG"));
        Assert.Throws<IOException>(() => File.OpenRead(Path.Combine(TestDataRoot.Folder, TestDataRoot.LockName)).Dispose());   // held for the whole run
    }
}
