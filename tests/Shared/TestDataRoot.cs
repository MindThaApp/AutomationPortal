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
    /// <summary>This run's own folder. Made when something is first written to it.</summary>
    internal static readonly string Folder = Path.Combine(Path.GetTempPath(), "automationportal-tests", "run-" + Guid.NewGuid().ToString("N"));

    [ModuleInitializer]
    internal static void Use()
    {
        Environment.SetEnvironmentVariable("AUTOMATIONPORTAL_NO_REAL_DATA", "1");
        Environment.SetEnvironmentVariable("AUTOMATIONPORTAL_DATA_ROOT", Folder);
        Environment.SetEnvironmentVariable("AUTOMATIONPORTAL_LOG", Path.Combine(Folder, "app.log"));
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try { if (Directory.Exists(Folder)) Directory.Delete(Folder, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        };
        RemoveOldRunFolders();
    }

    /// <summary>Folders an earlier run couldn't remove (a font still in use, a read-only file): only this class's own names, and only after a day.</summary>
    private static void RemoveOldRunFolders()
    {
        try
        {
            var parent = new DirectoryInfo(Path.GetDirectoryName(Folder)!);
            if (!parent.Exists) return;
            foreach (var old in parent.GetDirectories("run-*"))
            {
                if (!Guid.TryParseExact(old.Name[4..], "N", out _) || (old.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                if (DateTime.UtcNow - old.LastWriteTimeUtc < TimeSpan.FromDays(1)) continue;
                try { old.Delete(recursive: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

public class TestDataRootTests
{
    [Fact]
    public void This_test_project_runs_with_a_temp_data_root_and_the_guard_on()
    {
        Assert.Equal("1", Environment.GetEnvironmentVariable("AUTOMATIONPORTAL_NO_REAL_DATA"));
        Assert.Equal(TestDataRoot.Folder, Environment.GetEnvironmentVariable("AUTOMATIONPORTAL_DATA_ROOT"));
        Assert.StartsWith(Path.GetTempPath(), TestDataRoot.Folder);
        Assert.Equal(Path.Combine(TestDataRoot.Folder, "app.log"), Environment.GetEnvironmentVariable("AUTOMATIONPORTAL_LOG"));
    }
}
