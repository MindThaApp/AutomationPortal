using System.Runtime.CompilerServices;
using AutomationPortal.Core;
using AutomationPortal.TestSupport;
using Xunit;

namespace AutomationPortal.Actions.Documents.Tests;

/// <summary>
/// Items a test sends to the Recycle Bin go to a folder of the test run instead, unless the test stands in for the shell itself.
/// That folder is removed when the run ends, so only items inside the temp folder are taken.
/// </summary>
internal static class TestRunBin
{
    [ModuleInitializer]
    internal static void Install() => RecycleBin.TestRunBin = path =>
    {
        RefuseOutsideTemp(path);
        var bin = Path.Combine(TestDataRoot.Folder, "bin", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(bin);
        var target = Path.Combine(bin, Path.GetFileName(path.TrimEnd('\\', '/')));
        if (Directory.Exists(path)) Directory.Move(path, target); else File.Move(path, target);
        return ShellRecycle.Outcome.Recycled;
    };

    private static void RefuseOutsideTemp(string path)
    {
        var plain = path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal) ? path[4..] : path;
        var temp = Path.GetFullPath(Path.GetTempPath()).TrimEnd('\\') + "\\";
        if (!Path.GetFullPath(plain).StartsWith(temp, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"The test run's bin only takes items inside the temp folder, not \"{path}\".");
    }
}

public class TestRunBinTests
{
    [Fact]
    public void Recycling_in_a_test_moves_the_item_to_the_runs_own_folder()
    {
        using var d = new TempDir();
        var file = d.File("own-bin-check.txt", "x");
        RecycleBin.TestDriveHasBin.Value = _ => true;
        RecycleBin.TestBinSettings.Value = _ => new RecycleBin.BinSettings(false, 100 * 1024 * 1024);
        try { Assert.True(RecycleBin.TryRecycle(file)); }
        finally { RecycleBin.TestDriveHasBin.Value = null; RecycleBin.TestBinSettings.Value = null; }
        Assert.False(File.Exists(file));
        Assert.Single(Directory.GetFiles(Path.Combine(TestDataRoot.Folder, "bin"), "own-bin-check.txt", SearchOption.AllDirectories));
    }

    [Fact]
    public void The_runs_bin_refuses_a_path_outside_the_temp_folder()
    {
        // Made-up names: nothing is there, and nothing is created.
        var name = "automationportal-made-up-" + Guid.NewGuid().ToString("N");
        var temp = Path.GetTempPath().TrimEnd('\\');
        foreach (var outside in new[] { Path.Combine(Path.GetPathRoot(temp)!, name, "a.txt"), Path.Combine(temp, "..", name), temp + "-" + name })
            Assert.Throws<InvalidOperationException>(() => RecycleBin.TestRunBin!(outside));
    }

    [Fact]
    public void The_real_shell_refuses_a_direct_call_and_leaves_the_file()
    {
        using var d = new TempDir();
        var file = d.File("stays.txt", "x");
        Refusals.Throws<RealDataAccessException>(() => ShellRecycle.Send(file));
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void The_real_user_folders_throw_without_a_test_root()
    {
        Refusals.Throws<RealDataAccessException>(() => Folders.Downloads());
        Refusals.Throws<RealDataAccessException>(() => Folders.OneDrive());
        Refusals.Throws<RealDataAccessException>(() => Folders.NotesFolder());
    }
}
