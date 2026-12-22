using AutomationPortal.Core;
using AutomationPortal.Core.Testing;

namespace AutomationPortal.Actions.Documents.Tests;

/// <summary>
/// Moves between drives copy, check, then remove the original. The other drive is stood in for; every file is in the test's own
/// temp folder. An original is removed only when it is the very file whose contents are safe in the new place.
/// </summary>
public class CrossDriveMoveTests
{
    private static async Task OnAnotherDrive(Func<Task> body, Action<string>? beforeRemoving = null)
    {
        Transfer.TestOtherDrive.Value = true;
        Transfer.TestBeforeRemoving.Value = beforeRemoving;
        try { await body(); }
        finally { Transfer.TestOtherDrive.Value = null; Transfer.TestBeforeRemoving.Value = null; }
    }

    private static Task OnAnotherDrive(Action body, Action<string>? beforeRemoving = null) =>
        OnAnotherDrive(() => { body(); return Task.CompletedTask; }, beforeRemoving);

    /// <summary>Saves the way many programs do: the new version is written beside the file, the old one renamed away, the new one given its name.</summary>
    private static void SaveBySwapping(string path, string text)
    {
        var fresh = path + ".saving";
        File.WriteAllText(fresh, text);
        File.Move(path, path + ".bak");
        File.Move(fresh, path);
    }

    [Theory]
    [InlineData("new version, longer")]
    [InlineData("v2")]   // the same size as the old one
    public async Task AFileSavedAnewDuringTheMoveIsKept(string newer)
    {
        using var d = new TempDir();
        var src = d.File("in/report.txt", "v1");
        var target = Path.Combine(d.Folder("out"), "report.txt");
        string? note = null;
        await OnAnotherDrive(() => note = Transfer.MoveFile(src, target), beforeRemoving: p => SaveBySwapping(p, newer));
        Assert.Equal(newer, File.ReadAllText(src));
        Assert.Equal("v1", File.ReadAllText(target));
        Assert.NotNull(note);
        Assert.Contains("report.txt", note);
    }

    [Fact]
    public async Task AMoveStepRecordsAFileSavedAnewAsACopy()
    {
        using var d = new TempDir();
        using var host = T.Host();
        var src = d.File("in/report.txt", "v1");
        var action = new MoveFilesAction();
        var ctx = ActionTestHarness.CreateContext(host, action, ContentValue.Files(new[] { src }), ("folder", ParamValue.File(d.Folder("out"))));
        await OnAnotherDrive(() => action.RunAsync(ctx), beforeRemoving: p => SaveBySwapping(p, "v2"));
        Assert.Equal("v2", File.ReadAllText(src));
        ctx.Journal.Seal();
        Assert.DoesNotContain(ctx.Journal.Store.Read(ctx.Journal.RunId)!.Changes, c => c.Kind == FileChangeKind.Moved);
    }

    [Fact]
    public async Task UndoKeepsAFileSavedAnewWhileItIsMovedBack()
    {
        using var d = new TempDir();
        var store = new FileJournal(Path.Combine(d.Path, "journal"));
        var j = new RunFileJournal(store, "run1");
        var moved = d.File("out/report.txt", "v1");
        var from = Path.Combine(d.Folder("in"), "report.txt");
        j.Moved(from, moved);
        j.Seal();
        await OnAnotherDrive(() =>
        {
            var result = Assert.Single(FileUndo.Execute(store.Read("run1")!, store, _ => true));
            Assert.False(result.Done);
            Assert.Contains("report.txt", result.Problem);
        }, beforeRemoving: p => SaveBySwapping(p, "v2"));
        Assert.Equal("v2", File.ReadAllText(moved));
        Assert.Equal("v1", File.ReadAllText(from));
    }

    [Fact]
    public async Task ARetryKeepsAFileSavedAnewAtTheLastMoment()
    {
        using var d = new TempDir();
        var src = d.File("in/a.txt", "v1");
        var copied = d.File("out/a.txt", "v1");
        var j = new RunFileJournal(new FileJournal(Path.Combine(d.Path, "journal")), "run1");
        j.MoveLeftSource(src, copied, Transfer.Sha256Hex(copied));
        var swapped = false;
        await OnAnotherDrive(() => Transfer.Run(new[] { src }, Path.Combine(d.Path, "out"), "", ConflictMode.KeepBoth, move: true, journal: j, isRetry: true),
            beforeRemoving: p => { if (!swapped) { swapped = true; SaveBySwapping(p, "v2"); } });
        Assert.Contains("v2", new[] { src, Path.Combine(d.Path, "out", "a (2).txt") }.Where(File.Exists).Select(File.ReadAllText));
        Assert.Equal("v1", File.ReadAllText(copied));
    }

    // ---- Folders ----------------------------------------------------------------------------

    [Fact]
    public void MoveByCopyKeepsTheWholeSourceWhenACopyDiffersInContentButNotInSize()
    {
        using var d = new TempDir();
        d.File("t/a.txt", "12345");
        d.File("t/sub/b.txt", "abc");
        var src = Path.Combine(d.Path, "t");
        var target = Path.Combine(d.Path, "moved");
        Assert.Throws<ActionException>(() => Transfer.MoveByCopy(src, target,
            afterCopy: staging => File.WriteAllText(Path.Combine(staging, "sub", "b.txt"), "xyz")));   // same size, other bytes
        Assert.Equal("12345", File.ReadAllText(Path.Combine(src, "a.txt")));
        Assert.Equal("abc", File.ReadAllText(Path.Combine(src, "sub", "b.txt")));
        Assert.False(Directory.Exists(target));   // nothing half-moved into place
        Assert.Equal(new[] { src }, Directory.GetDirectories(d.Path));
    }

    [Fact]
    public async Task InAFolderAnEditThatKeepsSizeAndTimeAndAFileSavedAnewBothStayAndAreNamed()
    {
        using var d = new TempDir();
        d.File("album/fine.txt", "fine");
        var edited = Path.GetFullPath(d.File("album/edited.txt", "old"));
        var swapped = Path.GetFullPath(d.File("album/sub/swapped.txt", "v1"));
        var time = File.GetLastWriteTimeUtc(edited);
        var src = Path.Combine(d.Path, "album");
        var target = Path.Combine(d.Path, "moved");
        string? note = null;
        var swaps = 0;
        await OnAnotherDrive(() => note = Transfer.MoveByCopy(src, target, beforeRemovingOriginals: () =>
        {
            File.WriteAllText(edited, "NEW");
            File.SetLastWriteTimeUtc(edited, time);
        }), beforeRemoving: p =>
        {
            if (p != swapped) return;
            swaps++;
            SaveBySwapping(p, "v2");
            File.SetLastWriteTimeUtc(p, File.GetLastWriteTimeUtc(p + ".bak"));
        });
        Assert.Equal(1, swaps);
        Assert.False(File.Exists(Path.Combine(src, "fine.txt")));
        Assert.Equal("NEW", File.ReadAllText(edited));
        Assert.Equal("v2", File.ReadAllText(swapped));
        Assert.Equal("old", File.ReadAllText(Path.Combine(target, "edited.txt")));
        Assert.Contains("edited.txt", note);
        Assert.Contains("swapped.txt", note);
        Assert.DoesNotContain("fine.txt", note);
    }
}
