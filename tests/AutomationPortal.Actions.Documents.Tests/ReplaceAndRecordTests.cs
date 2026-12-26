using AutomationPortal.Core;
using AutomationPortal.Core.Testing;

namespace AutomationPortal.Actions.Documents.Tests;

/// <summary>What a move between drives does when it is cancelled, and that it says how far it is.</summary>
public class CrossDriveCancelTests
{
    private static void OnAnotherDrive(Action body)
    {
        Transfer.TestOtherDrive.Value = true;
        try { body(); }
        finally { Transfer.TestOtherDrive.Value = null; }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(60)]
    public void CancellingWhileAFolderIsCheckedLeavesTheOriginalWhole(int atPercent)
    {
        using var d = new TempDir();
        d.File("album/a.bin", new string('a', 200_000));
        d.File("album/sub/b.bin", new string('b', 200_000));
        File.SetAttributes(d.File("album/sub/read-only.bin", new string('c', 200_000)), FileAttributes.ReadOnly);
        var src = Path.Combine(d.Path, "album");
        d.Folder("out");
        using var cts = new CancellationTokenSource();
        var seen = 0;
        OnAnotherDrive(() => Assert.ThrowsAny<OperationCanceledException>(() =>
            Transfer.MoveFolder(src, Path.Combine(d.Path, "out", "album"), ct: cts.Token, progress: _ => { if (++seen >= atPercent / 20 + 1) cts.Cancel(); })));
        Assert.Equal(3, Directory.GetFiles(src, "*", SearchOption.AllDirectories).Length);
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(d.Path, "out")));   // no half copy left behind
        File.SetAttributes(Path.Combine(src, "sub", "read-only.bin"), FileAttributes.Normal);
    }

    [Fact]
    public void CancellingAfterTheFirstOriginalIsGoneFinishesTheMove()
    {
        using var d = new TempDir();
        d.File("album/a.txt", "a");
        d.File("album/b.txt", "b");
        var src = Path.Combine(d.Path, "album");
        var target = Path.Combine(d.Path, "moved");
        using var cts = new CancellationTokenSource();
        Transfer.TestBeforeRemoving.Value = _ => cts.Cancel();
        try { OnAnotherDrive(() => Assert.Null(Transfer.MoveFolder(src, target, ct: cts.Token))); }
        finally { Transfer.TestBeforeRemoving.Value = null; }
        Assert.False(Directory.Exists(src));
        Assert.Equal(2, Directory.GetFiles(target).Length);
    }

    [Fact]
    public void CancellingASingleFileKeepsItAndRemovesTheCopy()
    {
        using var d = new TempDir();
        var src = d.File("in/a.bin", new string('a', 3_000_000));
        d.Folder("out");
        using var cts = new CancellationTokenSource();
        OnAnotherDrive(() => Assert.ThrowsAny<OperationCanceledException>(() =>
            Transfer.MoveFile(src, Path.Combine(d.Path, "out", "a.bin"), ct: cts.Token, progress: _ => cts.Cancel())));
        Assert.Equal(3_000_000, new FileInfo(src).Length);
        Assert.Empty(Directory.GetFiles(Path.Combine(d.Path, "out")));
    }

    [Fact]
    public async Task AMoveStepSaysHowFarTheCheckIs()
    {
        using var d = new TempDir();
        using var host = T.Host();
        var src = d.File("in/a.bin", new string('a', 3_000_000));
        var said = new List<string>();
        Transfer.TestOtherDrive.Value = true;
        try { Transfer.Run(new[] { src }, d.Folder("out"), "", ConflictMode.KeepBoth, move: true, progress: said.Add); }
        finally { Transfer.TestOtherDrive.Value = null; }
        await Task.CompletedTask;
        Assert.Contains("Checking the copy of 'a.bin': 100%", said);
        Assert.False(File.Exists(src));
    }
}

/// <summary>Only the file that was read is ever removed; a link is removed as a link.</summary>
public class HeldFileTests
{
    [Fact]
    public void ALinkIsRemovedAndWhatItPointsAtStays()
    {
        using var d = new TempDir();
        var real = d.File("real.txt", "keep");
        var link = Path.Combine(d.Path, "link.txt");
        try { File.CreateSymbolicLink(link, real); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
        Transfer.TestOtherDrive.Value = true;
        try { Assert.Null(Transfer.MoveFile(link, Path.Combine(d.Path, "moved.txt"))); }
        finally { Transfer.TestOtherDrive.Value = null; }
        Assert.Equal("keep", File.ReadAllText(real));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(d.Path, "moved.txt")));
        Assert.Null(new FileInfo(link).LinkTarget);
        Assert.False(File.Exists(link));
    }

    [Fact]
    public void AFileSwappedForALinkIsLeftAlone()
    {
        using var d = new TempDir();
        var file = d.File("a.txt", "v1");
        var other = d.File("other.txt", "other");
        using var hold = HeldFile.Hold(file);
        File.Move(file, file + ".bak");
        try { File.CreateSymbolicLink(file, other); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
        Assert.Equal(HeldFile.Found.AnotherFile, HeldFile.Remove(hold, HeldFile.Sha256(hold), file, isLink: false));
        Assert.Equal("other", File.ReadAllText(file));
    }

    [Fact]
    public void AReadOnlyFileAndOneThatIsGoneAreNotReportedAsRemoved()
    {
        using var d = new TempDir();
        var file = d.File("a.txt", "v1");
        using (var hold = HeldFile.Hold(file))
        {
            File.SetAttributes(file, FileAttributes.ReadOnly);
            Assert.Throws<UnauthorizedAccessException>(() => HeldFile.Remove(hold, "", file, isLink: false));
            File.SetAttributes(file, FileAttributes.Normal);
            File.Move(file, file + ".bak");
            Assert.Equal(HeldFile.Found.Nothing, HeldFile.Remove(hold, "", file, isLink: false));
        }
        Assert.Equal("v1", File.ReadAllText(file + ".bak"));
    }

    [Fact]
    public void FlushingAReadOnlyCopyKeepsItReadOnlyAndItsTime()
    {
        using var d = new TempDir();
        var file = d.File("a.txt", "x");
        var time = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(file, time);
        File.SetAttributes(file, FileAttributes.ReadOnly);
        HeldFile.FlushToDisk(file);
        Assert.True(new FileInfo(file).IsReadOnly);
        Assert.Equal(time, File.GetLastWriteTimeUtc(file));
        File.SetAttributes(file, FileAttributes.Normal);
    }
}

/// <summary>An item moved aside for a replace is never lost track of, not even when the app is closed half way.</summary>
public class ReplacedItemsTests
{
    private static FileJournal Store(TempDir d) => new(Path.Combine(d.Path, "journal"));

    private static string[] Notes(TempDir d) =>
        Directory.Exists(Path.Combine(d.Path, "journal")) ? Directory.GetFiles(Path.Combine(d.Path, "journal"), "aside-*.json") : Array.Empty<string>();

    [Fact]
    public void TheOldFileKeepsItsNameUntilTheNewOneIsReady()
    {
        using var d = new TempDir();
        var src = d.File("in/a.bin", new string('n', 3_000_000));
        var target = d.File("out/a.bin", "old");
        var during = new List<string>();
        Transfer.TestOtherDrive.Value = true;
        try
        {
            Transfer.Run(new[] { src }, Path.Combine(d.Path, "out"), "", ConflictMode.Replace, move: true, recycle: p => { File.Delete(p); return true; },
                progress: _ => during.Add(File.ReadAllText(target)));
        }
        finally { Transfer.TestOtherDrive.Value = null; }
        Assert.NotEmpty(during);
        Assert.All(during, text => Assert.Equal("old", text));
        Assert.Equal(3_000_000, new FileInfo(target).Length);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AfterACrashTheOldItemGetsItsNameBackOrAnHonestOne(bool nameTaken)
    {
        using var d = new TempDir();
        var target = Path.GetFullPath(d.File("out/report.txt", "old"));
        var aside = Transfer.MoveAside(target, Store(d));
        ReplacedItems.Abandon(aside);   // the app is gone
        if (nameTaken) File.WriteAllText(target, "new");
        Assert.Single(Notes(d));

        var told = Assert.Single(ReplacedItems.Recover(Store(d)));

        var kept = nameTaken ? target + " (replaced)" : target;
        Assert.Equal("old", File.ReadAllText(kept));
        if (nameTaken) { Assert.Equal("new", File.ReadAllText(target)); Assert.Contains(kept, told); }
        else Assert.Contains("has its name back", told);
        Assert.Contains("report.txt", told);
        Assert.Empty(Notes(d));
        Assert.Empty(ReplacedItems.Recover(Store(d)));   // told once
    }

    [Fact]
    public void AFolderIsFoundAgainToo()
    {
        using var d = new TempDir();
        d.File("out/Album/a.jpg", "old");
        var target = Path.Combine(d.Path, "out", "Album");
        ReplacedItems.Abandon(Transfer.MoveAside(target, Store(d)));
        Assert.Single(ReplacedItems.Recover(Store(d)));
        Assert.Equal("old", File.ReadAllText(Path.Combine(target, "a.jpg")));
    }

    [Fact]
    public void AReplaceThatIsStillGoingOnIsLeftAlone()
    {
        using var d = new TempDir();
        var target = d.File("out/report.txt", "old");
        var aside = Transfer.MoveAside(target, Store(d));
        Assert.Empty(ReplacedItems.Recover(Store(d)));
        Assert.Equal("old", File.ReadAllText(aside));
        Assert.Null(Transfer.RestoreAside(aside, target, Path.GetDirectoryName(target)!));
        Assert.Empty(Notes(d));
    }

    [Fact]
    public void ANoteThatDoesNotFitIsNeverActedOn()
    {
        using var d = new TempDir();
        var victim = d.File("docs/secret.txt", "keep");
        Directory.CreateDirectory(Path.Combine(d.Path, "journal"));
        File.WriteAllText(Path.Combine(d.Path, "journal", "aside-1.json"),
            System.Text.Json.JsonSerializer.Serialize(new { Aside = victim, Target = Path.Combine(d.Path, "elsewhere.txt") }));
        File.WriteAllText(Path.Combine(d.Path, "journal", "aside-2.json"), "{\"Aside\":\"C:");
        Assert.Empty(ReplacedItems.Recover(Store(d)));
        Assert.Equal("keep", File.ReadAllText(victim));
        Assert.Empty(Notes(d));
    }

    [Fact]
    public void AnOldFileThatCantBePutBackIsNamedInTheErrorAndFoundLater()
    {
        using var d = new TempDir();
        var src = d.File("in/a.txt", "new");
        var target = d.File("out/a.txt", "old");
        var j = new RunFileJournal(Store(d), "run1");
        FileStream? hold = null;
        // A sync client opens the old file under its new name, and the move of the new one fails.
        Transfer.TestAfterMakingRoom.Value = aside =>
        {
            hold = new FileStream(aside, FileMode.Open, FileAccess.Read, FileShare.None);
            throw new IOException("no more room");
        };
        ActionException ex;
        try { ex = Assert.Throws<ActionException>(() => Transfer.Run(new[] { src }, Path.Combine(d.Path, "out"), "", ConflictMode.Replace, move: true, journal: j)); }
        finally { Transfer.TestAfterMakingRoom.Value = null; hold?.Dispose(); }
        var aside = Assert.Single(Directory.GetFiles(Path.Combine(d.Path, "out")));
        Assert.Contains(aside, ex.Message);
        j.Seal();
        Assert.Contains(j.Store.Read("run1")!.Changes, c => c.Kind == FileChangeKind.Renamed && c.Path == aside);
        Assert.Equal("new", File.ReadAllText(src));

        Assert.Single(ReplacedItems.Recover(j.Store));
        Assert.Equal("old", File.ReadAllText(target));
    }

    [Fact]
    public async Task TheNextFileStepPutsItBackAndSaysSo()
    {
        using var d = new TempDir();
        using var host = T.Host();
        var target = d.File("out/report.txt", "old");
        ReplacedItems.Abandon(Transfer.MoveAside(target, new FileJournal(host.Services.Paths)));
        await T.Run(host, new CopyFilesAction(), ContentValue.Files(new[] { d.File("in/other.txt", "x") }), ("folder", ParamValue.File(d.Folder("out"))));
        Assert.Equal("old", File.ReadAllText(target));
        Assert.Empty(Directory.GetFiles(new FileJournal(host.Services.Paths).Folder, "aside-*.json"));
    }
}

/// <summary>The run's record and messages: unconfirmed deletes, a bin that is too full, and the name an item has in the bin.</summary>
public class RecycleRecordTests
{
    private const long MB = 1024 * 1024;

    private static IReadOnlyList<FileChange> Changes(ActionContext ctx)
    {
        ctx.Journal.Seal();
        return ctx.Journal.Store.Read(ctx.Journal.RunId)?.Changes ?? Array.Empty<FileChange>();
    }

    private sealed class Listener : IRunObserver
    {
        public List<string> Progress { get; } = new();
        public void OnProgress(string uid, string message) => Progress.Add(message);
        public void OnStepStarted(string uid) { }
        public void OnStepFinished(string uid, ContentValue output, TimeSpan duration, string? error) { }
        public void OnVariableSet(string name, ContentValue value) { }
        public void OnLog(string message) { }
    }

    private static (ActionContext Ctx, Listener Heard) DeleteStep(TestHost host, params string[] files)
    {
        var heard = new Listener();
        var action = new DeleteFilesAction();
        var input = ContentValue.Files(files);
        var scope = new RunScope(host.Services, "Test Shortcut", input, new RunOptions { Observer = heard });
        return (new ActionContext(scope, ActionInstance.Create(action.Descriptor.Id), action.Descriptor, input), heard);
    }

    [Theory]
    [InlineData("GoneUnconfirmed", "didn't confirm")]
    [InlineData("Unfinished", "stopped waiting")]
    public async Task AnUnconfirmedDeleteIsInTheRecordAndUndoSaysWhereToLook(string outcome, string says)
    {
        using var d = new TempDir();
        using var host = T.Host();
        var (ctx, _) = DeleteStep(host, d.File("a.txt", "x"));
        await RecycleSafetyTests.WithBin(true, new(false, 100 * MB), p => { File.Delete(p); return Enum.Parse<ShellRecycle.Outcome>(outcome); },
            () => Assert.ThrowsAsync<ActionException>(() => new DeleteFilesAction().RunAsync(ctx)));
        var change = Assert.Single(Changes(ctx));
        Assert.Equal(outcome == "Unfinished" ? FileChangeKind.RecycleUnfinished : FileChangeKind.GoneUnconfirmed, change.Kind);
        Assert.True(ctx.Journal.WasDeleted(Path.Combine(d.Path, "a.txt")));   // so a retry doesn't claim it can't be found
        var step = Assert.Single(FileUndo.Plan(ctx.Journal.Store.Read(ctx.Journal.RunId)!));
        Assert.False(step.Automatic);
        Assert.Contains(says, step.Description);
    }

    [Fact]
    public async Task TheRealRunLeavesTheSameItemsAsThePreviewAndListsThem()
    {
        using var d = new TempDir();
        using var host = T.Host();
        var small1 = d.File("1.txt", "x");
        var big = d.File("2-big.bin", new string('x', 20_000));
        var small2 = d.File("3.txt", "x");
        var (ctx, _) = DeleteStep(host, small1, big, small2);
        await RecycleSafetyTests.WithBin(true, new(false, 8192), p => { File.Delete(p); return ShellRecycle.Outcome.Recycled; }, async () =>
        {
            var action = new DeleteFilesAction();
            var plan = new FileChangePlan();
            await action.PlanAsync(ctx, plan);
            var ex = await Assert.ThrowsAsync<ActionException>(() => action.RunAsync(ctx));
            Assert.Contains("1 of 3", ex.Message);
            Assert.Contains("2-big.bin", ex.Message);
            Assert.DoesNotContain("3.txt", ex.Message);
            Assert.Equal(plan.Changes.Where(c => c.Kind == PlannedChangeKind.Recycle).Select(c => c.Source), Changes(ctx).Select(c => c.Path));
        });
        Assert.True(File.Exists(big));
        Assert.False(File.Exists(small1) || File.Exists(small2));
    }

    [Fact]
    public async Task ARunThatSendsMoreThanTheBinHoldsSaysSoOnce()
    {
        using var d = new TempDir();
        using var host = T.Host();
        var files = Enumerable.Range(1, 5).Select(i => d.File($"{i}.bin", new string('x', 4096))).ToArray();
        var (ctx, heard) = DeleteStep(host, files);
        await RecycleSafetyTests.WithBin(true, new(false, 2 * 4096), p => { File.Delete(p); return ShellRecycle.Outcome.Recycled; }, () => new DeleteFilesAction().RunAsync(ctx));
        Assert.Single(heard.Progress, m => m.Contains("more to the Recycle Bin than it can hold"));

        var (fits, quiet) = DeleteStep(host, d.File("a.bin", "x"), d.File("b.bin", "x"));
        await RecycleSafetyTests.WithBin(true, new(false, 2 * 4096), p => { File.Delete(p); return ShellRecycle.Outcome.Recycled; }, () => new DeleteFilesAction().RunAsync(fits));
        Assert.DoesNotContain(quiet.Progress, m => m.Contains("than it can hold"));
    }

    [Fact]
    public async Task UndoNamesTheItemAsItIsCalledInTheBin()
    {
        using var d = new TempDir();
        var j = new RunFileJournal(new FileJournal(Path.Combine(d.Path, "journal")), "run1");
        var src = Path.GetDirectoryName(d.File("in/Album/new.jpg", "new"))!;
        d.File("out/Album/old.jpg", "old");
        string? inBin = null;
        await RecycleSafetyTests.WithBin(true, new(false, 100 * MB), p => { inBin = Path.GetFileName(p); Directory.Delete(p, true); return ShellRecycle.Outcome.Recycled; }, () =>
        {
            Transfer.Run(new[] { src }, Path.Combine(d.Path, "out"), "", ConflictMode.Replace, move: false, journal: j);
            j.Seal();
            var run = j.Store.Read("run1")!;
            Assert.Contains($"it is called '{inBin}'", Assert.Single(FileUndo.Plan(run)).Description);
            var result = Assert.Single(FileUndo.Execute(run, j.Store, p => { Directory.Delete(p, true); return true; }));
            Assert.Contains("rename it to 'Album'", result.Problem);
            return Task.CompletedTask;
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]    // "a.txt (replaced)" was taken, so the old one got another name
    public void TheUndoPlanNamesTheOldFileAsTheNextStartCalledIt(bool nameTaken)
    {
        using var d = new TempDir();
        var (_, run, target) = StoppedReplace(d, nameTaken);
        var plan = FileUndo.Plan(run, _ => true);
        Assert.All(plan, step => Assert.True(step.Automatic));
        var old = Assert.Single(plan, step => step.Change.Kind == FileChangeKind.RecycleUnfinished).Change.Path;
        Assert.Equal("old", File.ReadAllText(old));
        Assert.NotEqual(target, old);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UndoFindsTheOldFileUnderTheNameTheNextStartGaveIt(bool nameTaken)
    {
        using var d = new TempDir();
        var (store, run, target) = StoppedReplace(d, nameTaken);
        var done = FileUndo.Execute(run, store, p => { File.Delete(p); return true; }, default, _ => true);
        Assert.All(done, o => Assert.True(o.Done, o.Problem));
        Assert.Equal("old", File.ReadAllText(target));
        Assert.Equal(nameTaken, File.Exists(target + " (replaced)"));
        if (nameTaken) Assert.Equal("something else", File.ReadAllText(target + " (replaced)"));
    }

    /// <summary>A run that replaced out/a.txt and stopped before the old one was in the bin; the next start has given that one its new name.</summary>
    private static (FileJournal Store, JournaledRun Run, string Target) StoppedReplace(TempDir d, bool nameTaken)
    {
        var src = d.File("in/a.txt", "new");
        var target = d.File("out/a.txt", "old");
        if (nameTaken) d.File("out/a.txt (replaced)", "something else");
        var store = new FileJournal(Path.Combine(d.Path, "journal"));
        var j = new RunFileJournal(store, "run1");
        // Windows still held the old file when the run stopped waiting, so it kept its temporary name.
        var aside = Transfer.MoveAside(target, store);
        File.Copy(src, target);
        j.RecycleUnfinished(aside, target);
        j.Copied(src, target);
        j.Seal();
        ReplacedItems.Abandon(aside);
        Assert.Single(ReplacedItems.Recover(store));
        Assert.False(File.Exists(aside));
        return (store, store.Read("run1")!, target);
    }

    [Fact]
    public void UndoDoesNotTakeAnotherFileForTheOldOne()
    {
        using var d = new TempDir();
        var target = d.File("out/a.txt", "old");
        var store = new FileJournal(Path.Combine(d.Path, "journal"));
        var j = new RunFileJournal(store, "run1");
        var aside = Transfer.MoveAside(target, store);
        j.RecycleUnfinished(aside, target);
        j.Seal();
        ReplacedItems.Abandon(aside);
        File.Delete(aside);
        var other = d.File("out/a.txt (replaced)", "not it");

        var step = Assert.Single(FileUndo.Plan(store.Read("run1")!, _ => true));
        Assert.False(step.Automatic);
        Assert.Equal(aside, step.Change.Path);
        Assert.Equal("not it", File.ReadAllText(other));
    }

    /// <summary>Two files with the same contents and date, and names that begin the same.</summary>
    [Theory]
    [InlineData("ab.txt")]
    [InlineData("a (2).txt")]
    public void UndoDoesNotMixUpTwoOldFilesThatAreTheSame(string second)
    {
        using var d = new TempDir();
        var when = DateTime.UtcNow.AddDays(-1);
        var store = new FileJournal(Path.Combine(d.Path, "journal"));
        var j = new RunFileJournal(store, "run1");
        string Aside(string name)
        {
            var target = d.File("out/" + name, "same");
            File.SetLastWriteTimeUtc(target, when);
            var aside = Transfer.MoveAside(target, store);
            d.File("out/" + name, "new");
            j.RecycleUnfinished(aside, target);
            return aside;
        }
        var first = Aside("a.txt");
        var other = Aside(second);
        j.Seal();
        ReplacedItems.Abandon(first);
        ReplacedItems.Abandon(other);
        Assert.Equal(2, ReplacedItems.Recover(store).Count);

        string[] Now() => FileUndo.Plan(store.Read("run1")!, _ => true).Where(s => s.Automatic).Select(s => Path.GetFileName(s.Change.Path)).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { "a.txt (replaced)", second + " (replaced)" }.Order(StringComparer.Ordinal), Now());

        // The first one is really gone: the other is not taken for it.
        File.Delete(d.File("out/a.txt (replaced)"));
        Assert.Equal([second + " (replaced)"], Now());
    }

    /// <summary>One run replaced a.txt twice, both old ones the same. The first was kept; the second went to the bin after all.</summary>
    [Fact]
    public void UndoDoesNotTakeAnEarlierOldFileForALaterOne()
    {
        using var d = new TempDir();
        var when = DateTime.UtcNow.AddDays(-1);
        var store = new FileJournal(Path.Combine(d.Path, "journal"));
        var j = new RunFileJournal(store, "run1");
        var target = d.File("out/a.txt", "same");
        File.SetLastWriteTimeUtc(target, when);
        File.Move(target, target + " (replaced)");
        j.Renamed(target, target + " (replaced)");
        d.File("out/a.txt", "same");
        File.SetLastWriteTimeUtc(target, when);
        var aside = Transfer.MoveAside(target, store);
        j.RecycleUnfinished(aside, target);
        j.Seal();
        ReplacedItems.Abandon(aside);
        File.Delete(aside);

        var steps = FileUndo.Plan(store.Read("run1")!, _ => true);
        Assert.Equal(aside, Assert.Single(steps, s => s.Change.Kind == FileChangeKind.RecycleUnfinished).Change.Path);
        Assert.Single(steps, s => s.Automatic);
    }

    [Fact]
    public void UndoFindsAnOldFileThatGotItsNewNameDuringTheSameRun()
    {
        using var d = new TempDir();
        var target = d.File("out/a.txt", "old");
        var store = new FileJournal(Path.Combine(d.Path, "journal"));
        var j = new RunFileJournal(store, "run1");
        var aside = Transfer.MoveAside(target, store);
        d.File("out/a.txt", "new");
        j.RecycleUnfinished(aside, target);
        ReplacedItems.End(aside);
        Assert.Single(ReplacedItems.Recover(j.Store, j.NowAt));   // the next step of the run
        j.Seal();

        var step = Assert.Single(FileUndo.Plan(store.Read("run1")!, _ => true));
        Assert.True(step.Automatic);
        Assert.Equal(target + " (replaced)", step.Change.Path);
    }

    /// <summary>The run that crashed never finished its record; the next start gives the old file a name, and undo has to know it.</summary>
    [Theory]
    [InlineData(FileChangeKind.RecycleUnfinished)]
    [InlineData(FileChangeKind.Renamed)]   // giving it its name back failed before the run crashed
    public void UndoOfACrashedRunNamesTheOldFileAsItIsCalledNow(FileChangeKind kind)
    {
        using var d = new TempDir();
        var target = d.File("out/a.txt", "old");
        var store = new FileJournal(Path.Combine(d.Path, "journal"));
        var aside = Transfer.MoveAside(target, store);
        d.File("out/a.txt", "new");
        // As the crashed run left it: the change is there, the end of the run isn't.
        store.Append("crashed", new FileChange { Kind = kind, Path = aside, From = target });
        var journal = Path.Combine(store.Folder, "crashed.jsonl");
        var written = DateTime.UtcNow.AddDays(-2);
        File.SetLastWriteTimeUtc(journal, written);
        store.Append("other", new FileChange { Kind = FileChangeKind.Created, Path = d.File("out/b.txt", "b") });
        var other = File.ReadAllText(Path.Combine(store.Folder, "other.jsonl"));
        ReplacedItems.End(aside);

        var next = new RunFileJournal(store, "next");
        Assert.Single(ReplacedItems.Recover(next.Store, next.NowAt));

        var run = store.Read("crashed")!;
        Assert.Null(run.Final);
        Assert.Equal(written, File.GetLastWriteTimeUtc(journal), TimeSpan.FromSeconds(1));   // still as old, so it isn't kept longer than other runs
        var step = Assert.Single(FileUndo.Plan(run, _ => true));
        Assert.Equal(target + " (replaced)", step.Change.Path);
        Assert.DoesNotContain(Path.GetFileName(aside), step.Description);
        Assert.Equal(other, File.ReadAllText(Path.Combine(store.Folder, "other.jsonl")));

        // Not knowing how the file looked at the end, undo still leaves it alone.
        Assert.False(Assert.Single(FileUndo.Execute(run, store, _ => throw new InvalidOperationException("nothing is sent away"))).Done);
        Assert.Equal("old", File.ReadAllText(target + " (replaced)"));
        Assert.Equal("new", File.ReadAllText(target));
    }

    /// <summary>A line about the new name that came next to the run's own last line doesn't break what that one says.</summary>
    [Fact]
    public void ANewNameInTheRecordOfAFinishedRunStillLetsUndoFindTheOldFile()
    {
        using var d = new TempDir();
        var target = d.File("out/a.txt", "old");
        var store = new FileJournal(Path.Combine(d.Path, "journal"));
        var aside = Transfer.MoveAside(target, store);
        d.File("out/a.txt", "new");
        store.Append("run1", new FileChange { Kind = FileChangeKind.RecycleUnfinished, Path = aside, From = target });
        var looks = FileFingerprint.Of(aside)!;
        ReplacedItems.End(aside);
        Assert.Single(ReplacedItems.Recover(store));
        store.Seal("run1", [looks]);

        var step = Assert.Single(FileUndo.Plan(store.Read("run1")!, _ => true));
        Assert.True(step.Automatic);
        Assert.Equal(target + " (replaced)", step.Change.Path);
    }

    [Fact]
    public void UndoOfACrashedRunSaysNothingAboutAnOldFileThatHasItsOwnNameBack()
    {
        using var d = new TempDir();
        var target = d.File("out/a.txt", "old");
        var store = new FileJournal(Path.Combine(d.Path, "journal"));
        var aside = Transfer.MoveAside(target, store);
        store.Append("crashed", new FileChange { Kind = FileChangeKind.RecycleUnfinished, Path = aside, From = target });
        ReplacedItems.End(aside);

        Assert.Single(ReplacedItems.Recover(store));
        Assert.Equal("old", File.ReadAllText(target));
        Assert.Empty(store.Read("crashed")!.Changes);
    }

    [Fact]
    public void AnOldFileOnADriveThatHasGoneAwayKeepsItsNote()
    {
        using var d = new TempDir();
        var target = d.File("stick/a.txt", "old");
        var store = new FileJournal(Path.Combine(d.Path, "journal"));
        var aside = Transfer.MoveAside(target, store);
        Directory.Move(d.Folder("stick"), Path.Combine(d.Path, "away"));
        ReplacedItems.End(aside);
        Assert.Single(Directory.GetFiles(store.Folder, "aside-*"));

        Directory.Move(Path.Combine(d.Path, "away"), Path.Combine(d.Path, "stick"));
        Assert.Single(ReplacedItems.Recover(store));
        Assert.Equal("old", File.ReadAllText(target));
        Assert.Empty(Directory.GetFiles(store.Folder, "aside-*"));
    }

    [Fact]
    public void AReplaceThatWentWellLeavesNoNoteBehind()
    {
        using var d = new TempDir();
        var target = d.File("out/a.txt", "old");
        var store = new FileJournal(Path.Combine(d.Path, "journal"));
        var aside = Transfer.MoveAside(target, store);
        Assert.Single(Directory.GetFiles(store.Folder, "aside-*"));
        Assert.True(Transfer.DiscardAside(aside, Path.GetDirectoryName(target)!, p => { File.Delete(p); return ShellRecycle.Outcome.Recycled; }).Recycled);
        Assert.Empty(Directory.GetFiles(store.Folder, "aside-*"));
    }

    [Fact]
    public void AnOldItemThatWentUnconfirmedIsNamedAsItIsInTheBin()
    {
        using var d = new TempDir();
        var target = d.File("out/a.txt", "old");
        var store = new FileJournal(Path.Combine(d.Path, "journal"));
        var j = new RunFileJournal(store, "run1");
        var aside = target + ".autoportal-old-1a2b3c4d";
        Assert.False(Transfer.RecordOld(j, target, null, new Transfer.OldItem(false, null), aside));
        j.Seal();
        Assert.Contains("a.txt.autoportal-old-1a2b3c4d", Assert.Single(FileUndo.Plan(store.Read("run1")!, _ => true)).Description);
    }
}
