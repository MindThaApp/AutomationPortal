using AutomationPortal.Core;
using AutomationPortal.Core.Testing;

namespace AutomationPortal.Actions.Documents.Tests;

/// <summary>Copies that a crash left unfinished are named once at the next start and never deleted.</summary>
public class UnfinishedCopyTests
{
    private static FileJournal Store(TempDir d) => new(Path.Combine(d.Path, "journal"));

    private static string[] Notes(TempDir d) => Directory.Exists(Store(d).Folder) ? Directory.GetFiles(Store(d).Folder, "copying-*.json") : Array.Empty<string>();

    [Theory]
    [InlineData("out/video.mp4.autoportal-new-1a2b3c4d", false)]
    [InlineData("out/.Album.autoportal-copying-1a2b3c4d", true)]
    public void APartCopyIsNamedOnceAndKept(string name, bool folder)
    {
        using var d = new TempDir();
        var copy = Path.GetFullPath(Path.Combine(d.Path, name));
        if (folder) d.File(name + "/a.jpg", "half"); else d.File(name, "half");
        PartCopies.Begin(Store(d), copy);
        Assert.Empty(ReplacedItems.Recover(Store(d)));   // still being made
        PartCopies.Abandon(copy);                        // the app is gone

        Assert.Contains(copy, Assert.Single(ReplacedItems.Recover(Store(d))));
        Assert.True(File.Exists(copy) || Directory.Exists(copy));
        Assert.Empty(ReplacedItems.Recover(Store(d)));
        Assert.Empty(Notes(d));
    }

    [Fact]
    public void AFinishedCopyLeavesNoNoteAndNoSentence()
    {
        using var d = new TempDir();
        var j = new RunFileJournal(Store(d), "run1");
        var a = d.File("in/a.txt", "a");
        d.File("in/Album/b.txt", "b");
        Transfer.Run(new[] { a, Path.Combine(d.Path, "in", "Album") }, Path.Combine(d.Path, "out"), "", ConflictMode.KeepBoth, move: false, journal: j);
        Assert.Empty(Notes(d));
        Assert.Empty(ReplacedItems.Recover(Store(d)));
    }

    [Fact]
    public void ANoteThatPointsAtSomethingElseIsNotRepeated()
    {
        using var d = new TempDir();
        var mine = Path.GetFullPath(d.File("docs/secret.txt", "keep"));
        Directory.CreateDirectory(Store(d).Folder);
        File.WriteAllText(Path.Combine(Store(d).Folder, "copying-1.json"), System.Text.Json.JsonSerializer.Serialize(new { Copy = mine }));
        Assert.Empty(ReplacedItems.Recover(Store(d)));
        Assert.Equal("keep", File.ReadAllText(mine));
    }

    [Fact]
    public void AnItemThatStaysLockedIsToldAboutOnce()
    {
        using var d = new TempDir();
        var target = Path.GetFullPath(d.File("out/report.txt", "old"));
        var aside = Transfer.MoveAside(target, Store(d));
        ReplacedItems.Abandon(aside);
        using (new FileStream(aside, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var told = Assert.Single(ReplacedItems.Recover(Store(d)));
            Assert.Contains(aside, told);
            Assert.DoesNotContain("interrupted", told);
            Assert.Empty(ReplacedItems.Recover(Store(d)));
        }
        Assert.Contains("has its name back", Assert.Single(ReplacedItems.Recover(Store(d))));
        Assert.Equal("old", File.ReadAllText(target));
    }
}

/// <summary>What the numbers of a drive can and can't prove about a file.</summary>
public class FileNumberTests
{
    private static HeldFile.FileNumber N(ulong low, ulong high = 0) => new(1, low, high);

    [Fact]
    public void AllZerosAndAllOnesAreNoNumber()
    {
        Assert.True(HeldFile.Same(N(5), N(5)));
        Assert.False(HeldFile.Same(N(5), N(6)));
        Assert.False(HeldFile.Same(N(5), new HeldFile.FileNumber(2, 5, 0)));
        Assert.Null(HeldFile.Same(N(0), N(0)));
        Assert.Null(HeldFile.Same(N(ulong.MaxValue, ulong.MaxValue), N(ulong.MaxValue, ulong.MaxValue)));
        Assert.Null(HeldFile.Same(N(ulong.MaxValue), N(ulong.MaxValue)));
        Assert.Null(HeldFile.Same(null, N(5)));
    }

    [Theory]
    [InlineData("changing", "v1", true)]
    [InlineData("changing", "v2", false)]
    [InlineData("ones", "v1", true)]
    [InlineData("ones", "v2", false)]
    public void WhenTheNumbersCantTellTheContentsDecide(string drive, string now, bool removed)
    {
        using var d = new TempDir();
        var file = d.File("a.txt", "v1");
        ulong next = 10;
        using var hold = HeldFile.Hold(file);
        var sha = HeldFile.Sha256(hold);
        if (now != "v1") { File.Move(file, file + ".bak"); File.WriteAllText(file, now); }
        HeldFile.TestNumber.Value = () => drive == "ones" ? N(ulong.MaxValue, ulong.MaxValue) : N(next++);
        try { Assert.Equal(removed ? HeldFile.Found.Removed : HeldFile.Found.AnotherFile, HeldFile.Remove(hold, sha, file, isLink: false)); }
        finally { HeldFile.TestNumber.Value = null; }
        hold.Dispose();
        Assert.Equal(!removed, File.Exists(file));
        if (!removed) Assert.Equal(now, File.ReadAllText(file));
    }

    [Fact]
    public void TheNamesInAFolderCanBeWrittenToTheDisk()
    {
        using var d = new TempDir();
        Assert.True(HeldFile.FlushFolder(d.Path));
        Assert.False(HeldFile.FlushFolder(Path.Combine(d.Path, "missing")));
    }
}

/// <summary>The preview of a folder that is only the rest of an earlier move.</summary>
public class PartialMovePreviewTests
{
    [Fact]
    public async Task ThePreviewShowsTheRestGoingBesideTheFullFolder()
    {
        using var d = new TempDir();
        using var host = T.Host();
        d.File("in/Album/a.txt", "a");
        var open = d.File("in/Album/open.txt", "open");
        var src = Path.GetFullPath(Path.Combine(d.Path, "in", "Album"));
        var target = Path.GetFullPath(Path.Combine(d.Path, "out", "Album"));
        ActionContext Step() => ActionTestHarness.CreateContext(host, new MoveFilesAction(), ContentValue.FromItems(new ContentItem[] { new FolderItem(src) }),
            ("folder", ParamValue.File(Path.GetFullPath(d.Folder("out")))), ("ifExists", T.Choice("replace")));
        Transfer.TestOtherDrive.Value = true;
        try
        {
            using (new FileStream(open, FileMode.Open, FileAccess.Read, FileShare.Read)) await new MoveFilesAction().RunAsync(Step());
            var plan = new FileChangePlan();
            await new MoveFilesAction().PlanAsync(Step(), plan);
            var move = Assert.Single(plan.Changes);
            Assert.Equal(PlannedChangeKind.Move, move.Kind);
            Assert.Equal(target + " (2)", move.Target);
            Assert.Contains("earlier move", move.Describe());

            var moved = await new MoveFilesAction().RunAsync(Step());
            Assert.Equal(move.Target, Assert.Single(T.Paths(moved)));
        }
        finally { Transfer.TestOtherDrive.Value = null; }
        Assert.True(File.Exists(Path.Combine(target, "a.txt")));
    }
}
