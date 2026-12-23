using System.Diagnostics;
using AutomationPortal.TestSupport;
using Xunit;

namespace AutomationPortal.Core.Tests;

public sealed class OldRunFolderTests : IDisposable
{
    private readonly string _parent = Path.Combine(TestDataRoot.Folder, "old-runs-" + Guid.NewGuid().ToString("N")[..8]);

    public OldRunFolderTests() => Directory.CreateDirectory(_parent);

    public void Dispose() { try { Directory.Delete(_parent, true); } catch (IOException) { } }

    private static string RunName() => "run-" + Guid.NewGuid().ToString("N");

    private string Make(string name, int daysOld)
    {
        var folder = Path.Combine(_parent, name);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "left.txt"), "x");
        Age(folder, daysOld);
        return folder;
    }

    private static void Age(string folder, int days) => Directory.SetLastWriteTimeUtc(folder, DateTime.UtcNow.AddDays(-days));

    [Fact]
    public void An_old_folder_goes_and_a_recent_one_stays()
    {
        var old = Make(RunName(), 2);
        var ended = Make(RunName(), 0);
        TestDataRoot.HoldLock(ended).Dispose();   // a run that was stopped leaves its lock file behind
        Age(ended, 2);
        var recent = Make(RunName(), 0);

        TestDataRoot.RemoveOldRunFolders(_parent);

        Assert.False(Directory.Exists(old));
        Assert.False(Directory.Exists(ended));
        Assert.True(Directory.Exists(recent));
    }

    [Fact]
    public void A_folder_whose_run_is_still_going_stays_however_old_it_is()
    {
        var folder = Make(RunName(), 0);
        using (TestDataRoot.HoldLock(folder))
        {
            Age(folder, 400);
            TestDataRoot.RemoveOldRunFolders(_parent);
            Assert.True(File.Exists(Path.Combine(folder, "left.txt")));
        }
        TestDataRoot.RemoveOldRunFolders(_parent);
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public void Folders_with_another_name_or_deeper_down_stay()
    {
        var other = Make("run-notes", 9);
        var plain = Make("my-files", 9);
        var deeper = Make(Path.Combine("my-files", RunName()), 9);

        TestDataRoot.RemoveOldRunFolders(_parent);

        Assert.All(new[] { other, plain, deeper }, f => Assert.True(File.Exists(Path.Combine(f, "left.txt")), f));
    }

    [Fact]
    public void A_read_only_item_goes_too_and_one_behind_a_link_stays_as_it_is()
    {
        var target = Make("target", 9);
        var kept = Path.Combine(target, "left.txt");
        File.SetAttributes(kept, FileAttributes.ReadOnly);
        var old = Make(RunName(), 0);
        var sub = Directory.CreateDirectory(Path.Combine(old, "sub"));
        var file = Path.Combine(sub.FullName, "read-only.txt");
        File.WriteAllText(file, "x");
        File.SetAttributes(file, FileAttributes.ReadOnly);
        sub.Attributes |= FileAttributes.ReadOnly;
        MakeJunction(Path.Combine(old, "inside"), target);
        Age(old, 9);

        TestDataRoot.RemoveOldRunFolders(_parent, TimeSpan.Zero);

        Assert.False(Directory.Exists(old));
        Assert.True((File.GetAttributes(kept) & FileAttributes.ReadOnly) != 0);
        File.SetAttributes(kept, FileAttributes.Normal);
    }

    [Fact]
    public void Links_are_never_followed()
    {
        var target = Make("target", 9);
        var link = Path.Combine(_parent, RunName());
        MakeJunction(link, target);
        var old = Make(RunName(), 0);
        MakeJunction(Path.Combine(old, "inside"), target);
        Age(old, 9);

        TestDataRoot.RemoveOldRunFolders(_parent, TimeSpan.Zero);   // no minimum age: only being a link keeps it
        Assert.False(Directory.Exists(old));
        Assert.True(File.Exists(Path.Combine(target, "left.txt")));
        Assert.True(Directory.Exists(link));

        // The parent itself is a link: nothing behind it is touched.
        var real = Path.Combine(_parent, "real");
        Directory.CreateDirectory(real);
        var behind = Make(Path.Combine("real", RunName()), 9);
        var parentLink = Path.Combine(_parent, "parent-link");
        MakeJunction(parentLink, real);
        TestDataRoot.RemoveOldRunFolders(parentLink, TimeSpan.Zero);
        Assert.True(Directory.Exists(behind));

        Directory.Delete(link);
        Directory.Delete(parentLink);
    }

    private static void MakeJunction(string link, string target)
    {
        var psi = new ProcessStartInfo("cmd.exe", $"/d /c mklink /J \"{link}\" \"{target}\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        using var p = Process.Start(psi)!;
        p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
    }
}
