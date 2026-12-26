using AutomationPortal.Core;
using AutomationPortal.Core.Testing;

namespace AutomationPortal.Actions.Documents.Tests;

/// <summary>
/// A folder moved to another drive while one of its files was open: that file stays behind. What was left never takes the place of
/// the full folder, and the record says that the move is only partly done. The other drive is stood in for.
/// </summary>
public class PartialMoveTests
{
    private sealed class Moved : IDisposable
    {
        public readonly TempDir D = new();
        public readonly string Source, Out, Target;
        public readonly RunFileJournal Journal;
        public TransferResult First = null!;

        public Moved(string openFile = "open.txt")
        {
            D.File("in/Album/a.txt", "a");
            D.File("in/Album/b.txt", "b");
            var open = D.File("in/Album/" + openFile, "open");
            Source = Path.GetFullPath(Path.Combine(D.Path, "in", "Album"));
            Out = Path.GetFullPath(D.Folder("out"));
            Target = Path.Combine(Out, "Album");
            Journal = NewRun("run1");
            using (new FileStream(open, FileMode.Open, FileAccess.Read, FileShare.Read))   // read by another program that doesn't let go of it
                First = Move(Journal);
            Assert.True(File.Exists(open));
            Assert.Equal(3, Directory.GetFiles(Target).Length);
        }

        public RunFileJournal NewRun(string id) => new(new FileJournal(Path.Combine(D.Path, "journal")), id);

        public TransferResult Move(RunFileJournal journal, bool isRetry = false, ConflictMode mode = ConflictMode.Replace)
        {
            Transfer.TestOtherDrive.Value = true;
            try { return Transfer.Run(new[] { Source }, Out, "", mode, move: true, journal: journal, isRetry: isRetry, recycle: Bin); }
            finally { Transfer.TestOtherDrive.Value = null; }
        }

        public readonly List<string> Binned = new();

        private bool Bin(string path)
        {
            Binned.Add(path);
            Directory.Move(path, Path.Combine(D.Folder("bin"), Guid.NewGuid().ToString("N")));
            return true;
        }

        public void AssertFullFolderUntouched()
        {
            Assert.Empty(Binned);
            Assert.Equal(new[] { "a.txt", "b.txt", "open.txt" }, Directory.GetFiles(Target).Select(Path.GetFileName).OrderBy(n => n));
        }

        public void Dispose() => D.Dispose();
    }

    [Fact]
    public void ARetryCountsAFolderThisRunAlreadyMovedAsDone()
    {
        using var m = new Moved();
        var again = m.Move(m.Journal, isRetry: true);
        m.AssertFullFolderUntouched();
        Assert.Equal(m.Target, Assert.Single(again.Paths));
        Assert.Contains(again.Notes, n => n.Contains("open.txt"));
        Assert.True(File.Exists(Path.Combine(m.Source, "open.txt")));
    }

    [Fact]
    public void ALaterRunPutsTheRestBesideTheFullFolderAndNeverOverIt()
    {
        using var m = new Moved();
        var later = m.Move(m.NewRun("run2"));
        m.AssertFullFolderUntouched();
        var beside = Assert.Single(later.Paths);
        Assert.Equal("open", File.ReadAllText(Path.Combine(beside, "open.txt")));
        Assert.NotEqual(m.Target, beside);
        Assert.Contains(later.Notes, n => n.Contains("Album") && n.Contains("earlier move"));
        Assert.False(Directory.Exists(m.Source));

        // The rest is gone from there: a new folder of that name replaces as asked again.
        m.D.File("in/Album/new.txt", "new");
        m.Move(m.NewRun("run3"));
        Assert.Single(m.Binned);
        Assert.Equal("new", File.ReadAllText(Path.Combine(m.Target, "new.txt")));
    }

    [Fact]
    public void AFolderThatIsNewSinceThenReplacesAsAsked()
    {
        using var m = new Moved();
        Directory.Delete(m.Source, true);   // the person cleared the rest away
        Thread.Sleep(50);
        var folder = Directory.CreateDirectory(m.Source);
        folder.CreationTimeUtc = DateTime.UtcNow.AddMinutes(1);   // Windows gives a name used again within seconds its old creation time
        File.WriteAllText(Path.Combine(m.Source, "new.txt"), "new");
        m.Move(m.NewRun("run2"));
        Assert.Single(m.Binned);
        Assert.Equal(new[] { "new.txt" }, Directory.GetFiles(m.Target).Select(Path.GetFileName));
    }

    [Fact]
    public void APartlyMovedFolderIsNotRecordedAsMovedAndUndoLeavesItToThePerson()
    {
        using var m = new Moved();
        m.Journal.Seal();
        var run = m.Journal.Store.Read("run1")!;
        Assert.DoesNotContain(run.Changes, c => c.Kind == FileChangeKind.Moved);
        var step = Assert.Single(FileUndo.Plan(run));
        Assert.False(step.Automatic);
        Assert.Contains("in part", step.Description);
        Assert.Contains("1", step.Description);
        Assert.All(FileUndo.Execute(run, m.Journal.Store, _ => throw new InvalidOperationException("nothing may be sent")), o => Assert.False(o.Done));
        m.AssertFullFolderUntouched();
    }

    [Theory]
    [InlineData(true)]    // part of it stayed
    [InlineData(false)]   // it was moved whole, but something new has its old place
    public void UndoNeverSendsAwayAFolderThatHoldsWhatWasMoved(bool partly)
    {
        using var d = new TempDir();
        d.File("in/Album/a.txt", "a");
        var open = d.File("in/Album/open.txt", "open");
        d.File("out/Album/old.txt", "old");
        var src = Path.Combine(d.Path, "in", "Album");
        var target = Path.Combine(d.Path, "out", "Album");
        var j = new RunFileJournal(new FileJournal(Path.Combine(d.Path, "journal")), "run1");
        Transfer.TestOtherDrive.Value = true;
        try
        {
            using (partly ? new FileStream(open, FileMode.Open, FileAccess.Read, FileShare.Read) : null)
                Transfer.Run(new[] { src }, Path.Combine(d.Path, "out"), "", ConflictMode.Replace, move: true, journal: j,
                    recycle: p => { Directory.Delete(p, true); return true; });
        }
        finally { Transfer.TestOtherDrive.Value = null; }
        j.Seal();
        if (!partly) d.File("in/Album/someone-elses.txt", "x");

        var sent = new List<string>();
        var results = FileUndo.Execute(j.Store.Read("run1")!, j.Store, p => { sent.Add(p); return true; }, canRecycle: _ => true);
        Assert.Empty(sent);
        Assert.All(results, o => Assert.False(o.Done));
        Assert.Equal("a", File.ReadAllText(Path.Combine(target, "a.txt")));
    }

    // ---- Messages that must be true ---------------------------------------------------------

    private static string? OnAnotherDrive(Func<string?> move, Action<string>? beforeRemoving = null)
    {
        Transfer.TestOtherDrive.Value = true;
        Transfer.TestBeforeRemoving.Value = beforeRemoving;
        try { return move(); }
        finally { Transfer.TestOtherDrive.Value = null; Transfer.TestBeforeRemoving.Value = null; }
    }

    [Fact]
    public void AnOriginalThatWasRenamedMeanwhileIsNotSaidToBeStillThere()
    {
        using var d = new TempDir();
        var src = d.File("in/a.txt", "x");
        var note = OnAnotherDrive(() => Transfer.MoveFile(src, Path.Combine(d.Folder("out"), "a.txt")), beforeRemoving: p => File.Move(p, p + ".mine"));
        Assert.NotNull(note);
        Assert.DoesNotContain("left there", note);
        Assert.Contains("isn't in", note);
        Assert.Equal("x", File.ReadAllText(src + ".mine"));
    }

    [Fact]
    public void WhenOnlyALinkedFolderIsLeftTheNoteDoesNotSpeakOfChangedFiles()
    {
        using var d = new TempDir();
        d.File("in/Album/a.txt", "a");
        var elsewhere = Path.GetDirectoryName(d.File("elsewhere/keep.txt", "keep"))!;
        var link = Path.Combine(d.Path, "in", "Album", "link");
        var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{elsewhere}\"") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true };
        using (var p = System.Diagnostics.Process.Start(psi)!) p.WaitForExit();
        Assert.True(Directory.Exists(link));
        var note = OnAnotherDrive(() => Transfer.MoveFolder(Path.Combine(d.Path, "in", "Album"), Path.Combine(d.Path, "Album")));
        Assert.DoesNotContain("changed", note);
        Assert.Contains("link", note);
        Assert.Equal("keep", File.ReadAllText(Path.Combine(elsewhere, "keep.txt")));
        Directory.Delete(link);   // the junction only
    }

    [Fact]
    public async Task ACancelledDeleteSaysHowManyItNeverGotTo()
    {
        using var d = new TempDir();
        using var host = T.Host();
        var files = Enumerable.Range(1, 4).Select(i => d.File($"{i}.txt", "x")).ToArray();
        using var cts = new CancellationTokenSource();
        var action = new DeleteFilesAction();
        var input = ContentValue.Files(files);
        var scope = new RunScope(host.Services, "Test Shortcut", input, new RunOptions { CancellationToken = cts.Token });
        var ctx = new ActionContext(scope, ActionInstance.Create(action.Descriptor.Id), action.Descriptor, input);
        await RecycleSafetyTests.WithBin(true, new(false, 100 * 1024 * 1024), _ => { cts.Cancel(); return ShellRecycle.Outcome.Unfinished; }, async () =>
        {
            var ex = await Assert.ThrowsAsync<ActionException>(() => action.RunAsync(ctx));
            Assert.DoesNotContain("weren't deleted", ex.Message);   // the first may well be in the bin
            Assert.Contains("3 more", ex.Message);
        });
    }
}
