using System.Runtime.CompilerServices;
using AutomationPortal.Core;
using AutomationPortal.TestSupport;
using Xunit;

namespace AutomationPortal.Actions.Documents.Tests;

/// <summary>Items a test sends to the Recycle Bin go to a folder of the test run instead, unless the test stands in for the shell itself.</summary>
internal static class TestRunBin
{
    [ModuleInitializer]
    internal static void Install() => RecycleBin.TestRunBin = path =>
    {
        var bin = Path.Combine(TestDataRoot.Folder, "bin", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(bin);
        var target = Path.Combine(bin, Path.GetFileName(path.TrimEnd('\\', '/')));
        if (Directory.Exists(path)) Directory.Move(path, target); else File.Move(path, target);
        return ShellRecycle.Outcome.Recycled;
    };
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
